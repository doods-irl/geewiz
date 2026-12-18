//! Geewiz offline lighting reference. No dependencies.
mod hillside;
use std::{
    f32::consts::{PI, TAU},
    fs,
    io::{BufWriter, Write},
    ops::*,
};
#[derive(Clone, Copy, Default, Debug)]
struct V(f32, f32, f32);
const ZERO: V = V(0., 0., 0.);
fn splat(x: f32) -> V {
    V(x, x, x)
}
impl Add for V {
    type Output = Self;
    fn add(self, b: Self) -> Self {
        V(self.0 + b.0, self.1 + b.1, self.2 + b.2)
    }
}
impl Sub for V {
    type Output = Self;
    fn sub(self, b: Self) -> Self {
        V(self.0 - b.0, self.1 - b.1, self.2 - b.2)
    }
}
impl Mul for V {
    type Output = Self;
    fn mul(self, b: Self) -> Self {
        V(self.0 * b.0, self.1 * b.1, self.2 * b.2)
    }
}
impl Mul<f32> for V {
    type Output = Self;
    fn mul(self, b: f32) -> Self {
        self * splat(b)
    }
}
impl Neg for V {
    type Output = Self;
    fn neg(self) -> Self {
        ZERO - self
    }
}
impl V {
    fn dot(self, b: V) -> f32 {
        let V(x, y, z) = self * b;
        x + y + z
    }
    fn cross(self, b: V) -> V {
        let V(x, y, z) = self;
        let V(a, b, c) = b;
        V(y * c - z * b, z * a - x * c, x * b - y * a)
    }
    fn unit(self) -> V {
        self * self.dot(self).max(1e-30).sqrt().recip()
    }
    fn min(self, b: V) -> V {
        V(self.0.min(b.0), self.1.min(b.1), self.2.min(b.2))
    }
    fn max(self, b: V) -> V {
        -(-self).min(-b)
    }
    fn largest(self) -> f32 {
        self.0.max(self.1).max(self.2)
    }
    fn axis(self, i: usize) -> f32 {
        [self.0, self.1, self.2][i]
    }
}
struct Rng(u32);
impl Rng {
    fn next(&mut self) -> f32 {
        let mut x = self.0;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        self.0 = x;
        (x >> 8) as f32 / 16777216.
    }
    fn around(&mut self, n: V, z: f32) -> V {
        let tangent = n
            .cross(if n.0.abs() < 0.8 {
                V(1., 0., 0.)
            } else {
                V(0., 1., 0.)
            })
            .unit();
        let (s, c) = (TAU * self.next()).sin_cos();
        n * z + (tangent * c + n.cross(tangent) * s) * (1. - z * z).max(0.).sqrt()
    }
}
struct Tri {
    p: V,
    e: V,
    f: V,
    n: [V; 3],
    normal: V,
    area: f32,
    color: V,
    emit: V,
    metal: f32,
    alpha: f32,
}
impl Tri {
    fn weight(&self) -> f32 {
        self.area * self.emit.largest()
    }
    fn intersect(&self, o: V, d: V, hit: &mut Hit, id: usize) {
        let h = d.cross(self.f);
        let det = self.e.dot(h);
        if det.abs() < 1e-10 {
            return;
        }
        let a = o - self.p;
        let u = a.dot(h) / det;
        if !(0.0..=1.0).contains(&u) {
            return;
        }
        let q = a.cross(self.e);
        let v = d.dot(q) / det;
        if v < 0. || u + v > 1. {
            return;
        }
        let t = self.f.dot(q) / det;
        if t > 0.00001 && t < hit.t {
            *hit = Hit { t, id, u, v }
        }
    }
}
struct Hit {
    t: f32,
    id: usize,
    u: f32,
    v: f32,
}
struct Node {
    lo: V,
    hi: V,
    range: std::ops::Range<usize>,
    children: Option<Box<[Node; 2]>>,
}
impl Node {
    fn build(tris: &mut [Tri], base: usize) -> Self {
        let mut lo = splat(f32::INFINITY);
        let mut hi = -lo;
        for t in tris.iter() {
            for p in [t.p, t.p + t.e, t.p + t.f] {
                lo = lo.min(p);
                hi = hi.max(p)
            }
        }
        let range = base..base + tris.len();
        let children = if tris.len() > 5 {
            let span = hi - lo;
            let axis = if span.0 == span.largest() {
                0
            } else if span.1 > span.2 {
                1
            } else {
                2
            };
            let center = |t: &Tri| (t.p * 3. + t.e + t.f).axis(axis);
            let mid = tris.len() / 2;
            tris.select_nth_unstable_by(mid, |a, b| center(a).total_cmp(&center(b)));
            let (a, b) = tris.split_at_mut(mid);
            Some(Box::new([Self::build(a, base), Self::build(b, base + mid)]))
        } else {
            None
        };
        Self {
            lo: lo - splat(0.00001),
            hi: hi + splat(0.00001),
            range,
            children,
        }
    }
    fn visit(&self, tris: &[Tri], o: V, d: V, inv: V, hit: &mut Hit) {
        let a = (self.lo - o) * inv;
        let b = (self.hi - o) * inv;
        if a.min(b).largest().max(0.) > (-(-a.max(b)).largest()).min(hit.t) {
            return;
        }
        if let Some(nodes) = &self.children {
            for child in nodes.iter() {
                child.visit(tris, o, d, inv, hit)
            }
        } else {
            for i in self.range.clone() {
                tris[i].intersect(o, d, hit, i)
            }
        }
    }
}
struct World {
    tris: Vec<Tri>,
    root: Node,
    lights: Vec<(f32, usize)>,
    total: f32,
}
impl World {
    fn build(mut tris: Vec<Tri>) -> Self {
        let root = Node::build(&mut tris, 0);
        let mut total = 0.;
        let mut lights = vec![];
        for (i, t) in tris.iter().enumerate() {
            if t.weight() > 0. {
                total += t.weight();
                lights.push((total, i))
            }
        }
        assert!(total > 0., "Scene needs at least one emitting mesh");
        Self {
            tris,
            root,
            lights,
            total,
        }
    }
    fn hit(&self, o: V, d: V, limit: f32) -> Option<Hit> {
        let mut hit = Hit {
            t: limit,
            id: usize::MAX,
            u: 0.,
            v: 0.,
        };
        let inv = |x: f32| if x == 0. { 1e30 } else { x.recip() };
        self.root
            .visit(&self.tris, o, d, V(inv(d.0), inv(d.1), inv(d.2)), &mut hit);
        (hit.id != usize::MAX).then_some(hit)
    }
    fn light_pdf(&self, t: &Tri, d: V, r2: f32) -> f32 {
        t.emit.largest() * r2 / (self.total * t.normal.dot(d).abs().max(1e-9))
    }
}
// GGX microfacets and Lambertian diffuse. Return BRDF times cosine and
// the combined solid-angle density of the two sampling techniques.
fn bsdf(t: &Tri, n: V, v: V, l: V) -> (V, f32) {
    let nl = n.dot(l);
    let nv = n.dot(v);
    if nl <= 0. || nv <= 0. {
        return (ZERO, 0.);
    }
    let h = (v + l).unit();
    let nh = n.dot(h).clamp(0., 1.);
    let vh = v.dot(h).clamp(0.00001, 1.);
    let a2 = t.alpha * t.alpha;
    let dist = a2 / (PI * (1. + nh * nh * (a2 - 1.)).powi(2));
    let mask = |x: f32| 2. * x / (x + (a2 + (1. - a2) * x * x).sqrt());
    let f0 = splat(0.04) * (1. - t.metal) + t.color * t.metal;
    let f = f0 + (splat(1.) - f0) * (1. - vh).powi(5);
    let p = 0.2 + 0.8 * t.metal;
    (
        (splat(1.) - f) * t.color * ((1. - t.metal) * nl / PI)
            + f * (dist * mask(nv) * mask(nl) / (4. * nv)),
        (1. - p) * nl / PI + p * dist * nh / (4. * vh),
    )
}
fn mis(a: f32, b: f32) -> f32 {
    1. / (1. + (b / a).powi(2))
}
fn trace(w: &World, mut o: V, mut d: V, r: &mut Rng) -> (V, V) {
    let mut beta = splat(1.);
    let mut direct = ZERO;
    let mut full = ZERO;
    let mut previous = 0.;
    const MAX_SURFACES: usize = 6;
    for depth in 0..MAX_SURFACES {
        let Some(hit) = w.hit(o, d, f32::INFINITY) else {
            break;
        };
        let t = &w.tris[hit.id];
        if t.weight() > 0. {
            let weight = if depth == 0 {
                1.
            } else {
                mis(previous, w.light_pdf(t, d, hit.t * hit.t))
            };
            let energy = beta * t.emit * weight;
            if depth <= 1 {
                direct = direct + energy
            }
            full = full + energy;
            break;
        }
        let g = if t.normal.dot(d) > 0. {
            -t.normal
        } else {
            t.normal
        };
        let mut n = (t.n[0] * (1. - hit.u - hit.v) + t.n[1] * hit.u + t.n[2] * hit.v).unit();
        if n.dot(g) < 0. {
            n = -n
        }
        if n.dot(d) >= -0.0001 {
            n = g
        }
        o = o + d * hit.t + g * 0.0001;
        let pick = (r.next() * w.total).min(w.total.next_down());
        let index = w.lights.partition_point(|(end, _)| *end <= pick);
        let light = &w.tris[w.lights[index].1];
        let x = r.next().sqrt();
        let y = r.next();
        let delta = light.p + light.e * (x * (1. - y)) + light.f * (x * y) - o;
        let dist2 = delta.dot(delta);
        let l = delta.unit();
        if g.dot(l) > 0. && n.dot(l) > 0. && dist2 > 1e-8 {
            let pdf = w.light_pdf(light, l, dist2);
            let (f, p) = bsdf(t, n, -d, l);
            if w.hit(o, l, dist2.sqrt() - 0.0001).is_none() {
                // At the final surface only light sampling contributes.
                let weight = if depth + 1 == MAX_SURFACES {
                    1.
                } else {
                    mis(pdf, p)
                };
                let energy = beta * light.emit * f * (weight / pdf);
                if depth == 0 {
                    direct = direct + energy
                }
                full = full + energy;
            }
        }
        let glossy = r.next() < 0.2 + 0.8 * t.metal;
        let u = r.next();
        let next = if glossy {
            let h = r.around(n, ((1. - u) / (1. - u + t.alpha * t.alpha * u)).sqrt());
            if h.dot(d) >= 0. {
                break;
            }
            d - h * (2. * h.dot(d))
        } else {
            r.around(n, u.sqrt())
        };
        if g.dot(next) <= 0. {
            break;
        }
        let (f, p) = bsdf(t, n, -d, next);
        if p <= 0. {
            break;
        }
        previous = p;
        beta = beta * f * p.recip();
        d = next;
        if depth >= 2 {
            let survive = beta.largest().clamp(0.05, 0.95);
            if r.next() >= survive {
                break;
            }
            beta = beta * survive.recip();
        }
    }
    (direct, full)
}
struct Input<'a>(&'a [u8]);
impl Input<'_> {
    fn f(&mut self) -> f32 {
        let x = f32::from_le_bytes(self.0[..4].try_into().unwrap());
        self.0 = &self.0[4..];
        assert!(x.is_finite());
        x
    }
    fn v(&mut self) -> V {
        V(self.f(), self.f(), self.f())
    }
}
// Edge-aware preview only. Keep raw radiance estimates for comparisons.
#[derive(Clone, Copy)]
struct Guide {
    point: V,
    normal: V,
    metal: f32,
    color: V,
    radius: f32,
}
fn filter(raw: &[(V, V)], guides: &[Option<Guide>], width: usize, spp: usize) -> Vec<(V, V)> {
    let mut src = raw.to_vec();
    for step in [1isize, 2] {
        let mut dest = src.clone();
        for (i, pixel) in dest.iter_mut().enumerate() {
            let Some(a) = guides[i] else { continue };
            let mut sum = 0.;
            let mut direct = ZERO;
            let mut full = ZERO;
            for dy in -2..=2 {
                for dx in -2..=2 {
                    let x = (i % width) as isize + dx * step;
                    let y = (i / width) as isize + dy * step;
                    if x < 0 || x >= width as isize || y < 0 || y >= (src.len() / width) as isize {
                        continue;
                    }
                    let j = y as usize * width + x as usize;
                    let Some(b) = guides[j] else { continue };
                    if a.metal != b.metal || (a.color - b.color).dot(a.color - b.color) > 0.001 {
                        continue;
                    }
                    let distance = (b.point - a.point).dot(a.normal) / a.radius;
                    let angle = 1. - a.normal.dot(b.normal).clamp(0., 1.);
                    let delta = (src[j].1 - src[i].1)
                        .largest()
                        .max((src[i].1 - src[j].1).largest());
                    let contrast = delta / (0.07 * spp as f32 + src[i].1.largest() * 0.65);
                    let weight = (-0.32 * (dx * dx + dy * dy) as f32
                        - distance * distance * 2.
                        - angle * (50. + 600. * a.metal)
                        - contrast * contrast)
                        .exp();
                    direct = direct + src[j].0 * weight;
                    full = full + src[j].1 * weight;
                    sum += weight;
                }
            }
            if sum > 0. {
                *pixel = (direct * sum.recip(), full * sum.recip());
            }
        }
        src = dest;
    }
    src
}

fn main() {
    let args: Vec<_> = std::env::args().collect();
    if args.len() == 4 && args[1] == "--hillside" {
        return hillside::render(&args[2], args[3].parse().unwrap());
    }
    assert_eq!(args.len(), 5, "trace scene.bin prefix width spp");
    let start = std::time::Instant::now();
    let data = fs::read(&args[1]).unwrap();
    assert!(data.starts_with(b"GPT1") && data.len() >= 56 && (data.len() - 56) % 104 == 0);
    let mut reader = Input(&data[4..]);
    let (o, forward, right, up) = (reader.v(), reader.v(), reader.v(), reader.v());
    let scale = (reader.f().to_radians() * 0.5).tan();
    let mut triangles = vec![];
    while !reader.0.is_empty() {
        let p = reader.v();
        let n0 = reader.v();
        let e = reader.v() - p;
        let n1 = reader.v();
        let f = reader.v() - p;
        let n2 = reader.v();
        let normal = e.cross(f);
        let area = normal.dot(normal).sqrt() * 0.5;
        let color = reader.v().max(ZERO).min(splat(1.));
        let emit = reader.v().max(ZERO);
        let metal = reader.f().clamp(0., 1.);
        let alpha = (1. - reader.f()).clamp(0.1, 1.).powi(2);
        if area > 1e-10 {
            triangles.push(Tri {
                p,
                e,
                f,
                n: [n0.unit(), n1.unit(), n2.unit()],
                normal: normal.unit(),
                area,
                color,
                emit,
                metal,
                alpha,
            })
        }
    }
    let scene = World::build(triangles);
    let w = &scene;
    let width: usize = args[3].parse().unwrap();
    let spp: usize = args[4].parse().unwrap();
    assert!((16..=8192).contains(&width) && spp > 0);
    let height = width * 9 / 16;
    let threads = std::thread::available_parallelism().unwrap().get();
    let mut pixels = vec![(ZERO, ZERO); width * height];
    std::thread::scope(|scope| {
        for (worker, chunk) in pixels
            .chunks_mut(width * height.div_ceil(threads))
            .enumerate()
        {
            scope.spawn(move || {
                for (i, pixel) in chunk.iter_mut().enumerate() {
                    let x = i % width;
                    let y = i / width + worker * height.div_ceil(threads);
                    let mut rng = Rng(((y * width + x + 1) as u32).wrapping_mul(0x9e3779b9));
                    for _ in 0..spp {
                        let a =
                            (2. * (x as f32 + rng.next()) - width as f32) * scale / height as f32;
                        let b =
                            (height as f32 - 2. * (y as f32 + rng.next())) * scale / height as f32;
                        let (direct, full) =
                            trace(w, o, (forward + right * a + up * b).unit(), &mut rng);
                        pixel.0 = pixel.0 + direct;
                        pixel.1 = pixel.1 + full;
                    }
                }
            });
        }
    });
    println!(
        "{width}x{height}, {spp} spp, {threads} threads, {:.3}s",
        start.elapsed().as_secs_f64()
    );
    let guides: Vec<_> = (0..pixels.len())
        .map(|i| {
            let a = (2. * (i % width) as f32 + 1. - width as f32) * scale / height as f32;
            let b = (height as f32 - 2. * (i / width) as f32 - 1.) * scale / height as f32;
            let d = (forward + right * a + up * b).unit();
            let hit = w.hit(o, d, f32::INFINITY)?;
            let t = &w.tris[hit.id];
            if t.weight() > 0. {
                return None;
            }
            let n = (t.n[0] * (1. - hit.u - hit.v) + t.n[1] * hit.u + t.n[2] * hit.v).unit();
            Some(Guide {
                point: o + d * hit.t,
                normal: if n.dot(n) < 0.5 { t.normal } else { n },
                metal: t.metal,
                color: t.color,
                radius: hit.t * scale * 2. / height as f32,
            })
        })
        .collect();
    let preview = filter(&pixels, &guides, width, spp);
    for mode in ["direct", "full", "direct-preview", "full-preview"] {
        let pixels = if mode.ends_with("preview") {
            &preview
        } else {
            &pixels
        };
        let file = fs::File::create_new(format!("{}-{mode}.ppm", args[2])).unwrap();
        let mut out = BufWriter::new(file);
        writeln!(out, "P6\n{width} {height}\n255").unwrap();
        let mut mean = 0f64;
        for &(a, b) in pixels {
            let v = if mode.starts_with("direct") { a } else { b } * (1. / spp as f32);
            mean += v.dot(V(0.2126, 0.7152, 0.0722)) as f64;
            let encode = |c: f32| {
                let x = c * 0.65;
                let m = x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14);
                (255. * m.clamp(0., 1.).powf(1. / 2.2) + 0.5) as u8
            };
            out.write_all(&[encode(v.0), encode(v.1), encode(v.2)])
                .unwrap();
        }
        out.flush().unwrap();
        println!(
            "{mode} mean linear luminance {:.5}",
            mean / pixels.len() as f64
        );
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn plane(z: f32, size: f32, emission: f32) -> Tri {
        let normal = V(0., 0., 1.);
        Tri {
            p: V(-size, -size, z),
            e: V(2. * size, 0., 0.),
            f: V(size, 2. * size, 0.),
            normal,
            n: [normal; 3],
            area: 2. * size * size,
            color: splat(0.8),
            emit: splat(emission),
            metal: 0.,
            alpha: 0.7,
        }
    }

    #[test]
    fn nearest_hit_obeys_shadow_distance() {
        let w = World::build((1..12).rev().map(|z| plane(z as f32, 1., 1.)).collect());
        let d = V(0., 0., 1.);
        assert!(w.hit(ZERO, d, 0.9).is_none());
        assert!(w.hit(ZERO, -d, 20.).is_none());
        assert_eq!(w.hit(ZERO, d, 20.).unwrap().t, 1.);
    }

    #[test]
    fn visible_emitter_is_counted_once() {
        let w = World::build(vec![plane(2., 1., 4.)]);
        let (a, b) = trace(&w, ZERO, V(0., 0., 1.), &mut Rng(1));
        assert_eq!(a.0, 4.);
        assert_eq!(b.0, 4.);
        assert!((mis(1., 3.) + mis(3., 1.) - 1.).abs() < 1e-6);
    }

    #[test]
    fn ceiling_adds_bounce_without_changing_direct_light() {
        fn measure(ceiling: bool) -> (f32, f32) {
            let mut scene = vec![plane(0., 12., 0.), plane(2., 1., 4.)];
            if ceiling {
                scene.push(plane(3., 12., 0.))
            }
            let w = World::build(scene);
            let mut a = 0.;
            let mut b = 0.;
            for i in 1u32..=2048 {
                let (x, y) = trace(
                    &w,
                    V(0., 0., 1.),
                    V(0., 0., -1.),
                    &mut Rng(i.wrapping_mul(0x9e3779b9)),
                );
                a += x.0;
                b += y.0;
            }
            (a, b)
        }
        let (a, b) = measure(false);
        let (c, d) = measure(true);
        assert!(a > 0.);
        assert_eq!(a, b);
        assert_eq!(a, c);
        assert!(d > c);
    }
}
