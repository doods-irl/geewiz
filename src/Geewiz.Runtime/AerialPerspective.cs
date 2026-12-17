using System.Numerics;

namespace Geewiz;

/// <summary>Camera-relative atmospheric path integrals. Three bands store RGB transmission,
/// phase-independent Rayleigh light and Mie light, all in linear space.</summary>
public sealed class AerialPerspective
{
    public const int Width = 128, Rows = 65;
    public const float RangeKm = 100;
    readonly Texture _map = Texture.OfFloats("Aerial perspective", Width, Rows*3, new float[Width*Rows*12]);
    (float Height, float SunY, float Scale, float Radius, float Top, Vector3 Air, float AirHeight,
        float Haze, float HazeHeight, float Scatter, Vector3 Ozone) _key;
    public Texture Update(Atmosphere a, float cameraMetres, Vector3 sun, float scale)
    {
        // Solar azimuth, phase and incident colour are evaluated in the shader. Camera
        // translation parallel to the ground never invalidates the path integrals.
        float height = MathF.Round(Math.Max(0,cameraMetres)/5)*.005f;
        float sunY = MathF.Round(Math.Clamp(sun.Y,-1,1)*2000)/2000;
        var key = (height,sunY,scale,a.PlanetRadius,a.AtmosphereRadius,a.Rayleigh,a.RayleighHeight,
            a.MieExtinction,a.MieHeight,a.MieScattering,a.Ozone);
        if (key == _key) return _map;
        var incoming = new Vector3(MathF.Sqrt(Math.Max(0,1-sunY*sunY)),sunY,0);
        var data = _map.Floats!;
        Parallel.For(0,Rows,y =>
        {
            float v = 2f*y/(Rows-1)-1;
            float elevation = v*Math.Abs(v);
            float last = 0;
            Vector3 trans = Vector3.One, air = default, mist = default;
            float radius = a.PlanetRadius + height;
            for (int x=0; x<Width; x++)
            {
                float t = (float)x/(Width-1);
                float end = t*t*RangeKm;
                float d = .5f*(last+end);
                float h = Math.Max(0,MathF.Sqrt(radius*radius + d*(d+2*radius*elevation))-a.PlanetRadius);
                if (h < a.AtmosphereRadius-a.PlanetRadius && x>0)
                {
                    var density = a.Density(h);
                    var extinction = a.Rayleigh*density.X + new Vector3(a.MieExtinction*density.Y) + a.Ozone*density.Z;
                    var tau = extinction * (Math.Max(0,scale)*(end-last));
                    var through = new Vector3(MathF.Exp(-tau.X), MathF.Exp(-tau.Y), MathF.Exp(-tau.Z));
                    var energy = trans * a.SunTransmittance(incoming,h) * (Vector3.One-through)
                        / Vector3.Max(extinction,new Vector3(1e-9f));
                    air += energy * a.Rayleigh * density.X;
                    mist += energy * (a.MieScattering*density.Y);
                    trans *= through;
                }
                last = end;
                int at = (y*Width+x)*4;
                Store(at,trans);
                Store(at + Width*Rows*4,air);
                Store(at + Width*Rows*8,mist);
            }
        });
        _key = key;
        _map.Touch();
        return _map;

        void Store(int offset,Vector3 value)
        {
            data[offset]=value.X; data[offset+1]=value.Y; data[offset+2]=value.Z; data[offset+3]=1;
        }
    }
}
