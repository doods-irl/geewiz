//! Multi-view voxel path tracing for the offline Hillside capture.
use super::*;
const NX: i32 = 512;
const NY: i32 = 224;
const NZ: i32 = 576;
const CELL: f32 = 0.105;
const OFFSET: V = V(256., 96., 130.);
#[derive(Clone, Copy, Default)]
struct Surface {
    p: V,
    n: V,
    rho: V,
    visibility: f32,
}
struct View {
    width: usize,
    height: usize,
    pixels: Vec<Surface>,
}
fn rgb(data: &[u8], i: usize) -> V {
    let p = &data[4 * i..];
    V(p[0] as f32, p[1] as f32, p[2] as f32) * (1. / 255.)
}
fn capture(input: &mut Input, folder: &str, id: usize) -> View {
    let eye = input.v();
    let forward = input.v();
    let right = forward.cross(V(0., 1., 0.)).unit();
    let up = right.cross(forward);
    let scale = (input.f() * 0.5).tan();
    let width = input.f().to_bits() as usize;
    let height = input.f().to_bits() as usize;
    let load = |mode| fs::read(format!("{folder}/{id}-{mode}.rgba")).unwrap();
    let albedo = load(1);
    let normals = load(5);
    let ranges = load(42);
    let mut pixels = vec![Surface::default(); width * height];
    let linear = |x: f32| x.powf(2.2);
    for (i, s) in pixels.iter_mut().enumerate() {
        let z = u16::from_be_bytes([ranges[4 * i], ranges[4 * i + 1]]) as f32 / 512.;
        if z == 0. || z > 80. {
            continue;
        }
        let x = ((i % width) as f32 + 0.5 - width as f32 * 0.5) * 2. * scale / height as f32;
        let y = (height as f32 * 0.5 - (i / width) as f32 - 0.5) * 2. * scale / height as f32;
        let ray = (forward + right * x + up * y).unit();
        let c = rgb(&albedo, i);
        *s = Surface {
            p: eye + ray * z,
            n: (rgb(&normals, i) * 2. - splat(1.)).unit(),
            rho: V(linear(c.0), linear(c.1), linear(c.2)),
            visibility: ranges[4 * i + 2] as f32 / 255.,
        };
    }
    View {
        width,
        height,
        pixels,
    }
}
// A shared sparse surface list indexed by camera-relative occupancy cells.
// Each occupied cell stores a sample of the closest-to-camera render last.
struct Grid {
    cells: Vec<u32>,
    coarse: Vec<u8>,
    samples: Vec<Surface>,
}
fn index(x: i32, y: i32, z: i32) -> usize {
    ((z * NY + y) * NX + x) as usize
}
fn block(x: i32, y: i32, z: i32) -> usize {
    (((z >> 3) * (NY / 8) + (y >> 3)) * (NX / 8) + (x >> 3)) as usize
}
fn inside(x: i32, y: i32, z: i32) -> bool {
    (x as u32) < NX as u32 && (y as u32) < NY as u32 && (z as u32) < NZ as u32
}
fn cell(p: V) -> V {
    p * CELL.recip() + OFFSET
}
impl Grid {
    fn new() -> Self {
        Self {
            cells: vec![0; (NX * NY * NZ) as usize],
            coarse: vec![0; (NX * NY * NZ / 512) as usize],
            samples: vec![Surface::default()],
        }
    }
    fn insert(&mut self, s: Surface) {
        if s.n.dot(s.n) < 0.9 {
            return;
        }
        let p = cell(s.p);
        let (x, y, z) = (p.0.floor() as i32, p.1.floor() as i32, p.2.floor() as i32);
        if !inside(x, y, z) {
            return;
        }
        let slot = &mut self.cells[index(x, y, z)];
        if *slot == 0 {
            *slot = self.samples.len() as u32;
            self.samples.push(s)
        } else {
            self.samples[*slot as usize] = s
        }
        self.coarse[block(x, y, z)] = 1;
    }
    // Walk the ray to the next cell boundary, skipping empty 8³ groups.
    fn cast(&self, o: V, d: V) -> Option<&Surface> {
        let inv = |x: f32| if x.abs() < 1e-9 { 1e10 } else { x.recip() };
        let r = V(inv(d.0), inv(d.1), inv(d.2));
        let o = cell(o);
        let mut t = 0.85;
        for _ in 0..1300 {
            let p = o + d * t;
            if p.0 < 0. || p.1 < 0. || p.2 < 0. {
                return None;
            }
            let (x, y, z) = (p.0 as i32, p.1 as i32, p.2 as i32);
            if !inside(x, y, z) {
                return None;
            }
            let empty = self.coarse[block(x, y, z)] == 0;
            if !empty {
                let id = self.cells[index(x, y, z)];
                if id != 0 {
                    return Some(&self.samples[id as usize]);
                }
            }
            let size = if empty { 8 } else { 1 };
            let exit = |x: i32, r: f32, origin: f32| {
                (((x & -size) + if r > 0. { size } else { 0 }) as f32 - origin) * r
            };
            t = exit(x, r.0, o.0)
                .min(exit(y, r.1, o.1))
                .min(exit(z, r.2, o.2))
                + 0.0002;
        }
        None
    }
}
struct Day {
    sun: V,
    color: V,
}
impl Day {
    fn solar(&self, s: &Surface) -> V {
        let nl = self.sun.dot(s.n);
        self.color * (s.visibility * nl.max(0.))
    }
    fn sky(&self, dir: V) -> V {
        if dir.1 < 0. {
            return V(0.065, 0.073, 0.048);
        }
        let h = 1. - dir.1;
        V(0.22, 0.34, 0.57) + V(0.23, 0.16, 0.04) * (h * h)
    }
    fn indirect(&self, grid: &Grid, s: &Surface, r: &mut Rng) -> (V, V) {
        let mut n = s.n;
        let mut p = s.p;
        let mut throughput = splat(1.);
        let mut bounce = ZERO;
        for depth in 0..4 {
            let z = r.next().sqrt();
            let ray = r.around(n, z);
            let Some(hit) = grid.cast(p + n * (CELL * 0.8), ray) else {
                let energy = throughput * self.sky(ray);
                return if depth == 0 {
                    (energy, ZERO)
                } else {
                    (ZERO, bounce + energy)
                };
            };
            throughput = throughput * hit.rho;
            bounce = bounce + throughput * self.solar(hit);
            if throughput.largest() < 0.002 {
                break;
            }
            p = hit.p;
            n = if hit.n.dot(ray) > 0. { -hit.n } else { hit.n };
        }
        (ZERO, bounce)
    }
}
fn encode(x: f32) -> u8 {
    (255. * x.clamp(0., 1.).powf(1. / 2.2) + 0.5) as u8
}
fn film(c: f32) -> f32 {
    let x = c * 0.92;
    x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14)
}
pub(super) fn render(folder: &str, spp: usize) {
    assert!(spp > 0);
    let start = std::time::Instant::now();
    let data = fs::read(format!("{folder}/views.bin")).unwrap();
    let mut input = Input(&data);
    let day = Day {
        sun: input.v(),
        color: input.v() * input.f(),
    };
    let view = capture(&mut input, folder, 0);
    let mut grid = Grid::new();
    for id in 1..8 {
        for s in capture(&mut input, folder, id).pixels {
            grid.insert(s)
        }
    }
    for &s in &view.pixels {
        grid.insert(s)
    }
    let (w, h) = (view.width, view.height);
    let lit = fs::read(format!("{folder}/0-0.rgba")).unwrap();
    let transmission = fs::read(format!("{folder}/0-28.rgba")).unwrap();
    let mut raw = vec![(ZERO, ZERO); w * h];
    let mut guides = vec![None; w * h];
    for (i, s) in view.pixels.iter().enumerate() {
        if s.n.dot(s.n) > 0.9 && s.p.dot(s.p) < 42. * 42. {
            guides[i] = Some(Guide {
                point: s.p,
                normal: s.n,
                metal: 0.,
                color: ZERO,
                radius: 0.04 + s.p.dot(s.p).sqrt() * 0.01,
            });
        }
    }
    println!(
        "{} occupied cells, {} primary samples",
        grid.samples.len() - 1,
        guides.iter().flatten().count()
    );
    let g = &grid;
    let day = &day;
    let guides = &guides;
    let pixels = &view.pixels;

    let jobs = std::sync::Mutex::new(raw.chunks_mut(1024).enumerate());
    std::thread::scope(|scope| {
        for _ in 0..std::thread::available_parallelism().unwrap().get() {
            scope.spawn(|| {
                while let Some((k, chunk)) = {
                    let mut lock = jobs.lock().unwrap();
                    lock.next()
                } {
                    for (j, v) in chunk.iter_mut().enumerate() {
                        let i = k * 1024 + j;
                        if guides[i].is_none() {
                            continue;
                        }
                        let mut r = Rng(((i + 1) as u32).wrapping_mul(0x9e3779b9));
                        for _ in 0..spp {
                            let (sky, b) = day.indirect(g, &pixels[i], &mut r);
                            v.0 = v.0 + sky;
                            v.1 = v.1 + b;
                        }
                    }
                }
            });
        }
    });
    println!("Traced in {:?}", start.elapsed());
    let filtered = filter(&raw, guides, w, spp);
    for mode in ["hybrid", "bounce", "without-bounce"] {
        let mut out = BufWriter::new(fs::File::create(format!("{folder}/{mode}.ppm")).unwrap());
        writeln!(out, "P6\n{w} {h}\n255").unwrap();
        for (i, s) in pixels.iter().enumerate() {
            let lit = rgb(&lit, i);
            let d = s.p.dot(s.p).sqrt();
            let f = if guides[i].is_some() {
                ((42. - d) / 13.).clamp(0., 1.)
            } else {
                0.
            };
            let f = f * f * (3. - 2. * f);
            let sky = filtered[i].0 * (1. / spp as f32);
            let b = filtered[i].1 * (1. / spp as f32);
            let light = day.solar(s) + sky + if mode == "hybrid" { b } else { ZERO };
            let through = rgb(&transmission, i);
            let c = s.rho * light
                + V(
                    through.0.powf(2.2),
                    through.1.powf(2.2),
                    through.2.powf(2.2),
                );
            let mix = |a: f32, l: f32| film(a) * f + l.powf(2.2) * (1. - f);
            let pixel = if mode == "bounce" {
                s.rho * b * (f * 15.)
            } else {
                V(mix(c.0, lit.0), mix(c.1, lit.1), mix(c.2, lit.2))
            };
            out.write_all(&[encode(pixel.0), encode(pixel.1), encode(pixel.2)])
                .unwrap();
        }
        out.flush().unwrap();
    }
    println!("Finished in {:?}", start.elapsed());
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rays_find_the_nearest_surface_in_both_directions() {
        let mut grid = Grid::new();
        let n = V(1., 0., 0.);
        for x in [-6., 3., 8.] {
            grid.insert(Surface {
                p: V(x, 0., 0.),
                n,
                ..Surface::default()
            });
        }
        assert_eq!(grid.cast(ZERO, n).unwrap().p.0, 3.);
        assert_eq!(grid.cast(ZERO, -n).unwrap().p.0, -6.);
        assert!(grid.cast(ZERO, V(0., 1., 0.)).is_none());
    }
    #[test]
    fn an_empty_grid_returns_skylight_without_color_bleeding() {
        let day = Day {
            sun: V(0., 1., 0.),
            color: splat(1.),
        };
        let s = Surface {
            n: day.sun,
            ..Surface::default()
        };
        let (sky, bounce) = day.indirect(&Grid::new(), &s, &mut Rng(33));
        assert!(sky.2 > sky.0 && sky.0 > 0.);
        assert_eq!(bounce.largest(), 0.);
    }
}
