using System.Numerics;

namespace Geewiz;

/// <summary>Upper hemisphere in sun-relative coordinates. The disc and weather are composited separately.</summary>
public sealed class SkyRadianceTable
{
    public const int Width = 25, Height = 65;
    readonly Texture _map = Texture.OfFloats("Sky radiance",Width,Height,new float[Width*Height*4]);
    int? _last;

    public Texture Update(Atmosphere a, Vector3 sun, float metres)
    {
        float altitude = Math.Max(.001f, MathF.Round(metres / 10) * .01f);
        float sy = Math.Clamp(MathF.Round(sun.Y * 4000) / 4000,-1,1);
        var key = new HashCode();
        key.Add((sy,altitude,a.PlanetRadius,a.AtmosphereRadius,a.GroundAlbedo));
        key.Add((a.MieHeight,a.MieExtinction,a.MieScattering,a.MieAnisotropy,a.MultipleScattering));
        key.Add((a.Rayleigh,a.RayleighHeight,a.Ozone,a.OzoneAltitude,a.OzoneThickness));
        int signature = key.ToHashCode();
        if (_last == signature) return _map;
        var light = new Vector3(MathF.Sqrt(1-sy*sy),sy,0);
        var values = _map.Floats!;
        Parallel.For(0, Height, row =>
        {
            float t = (float)row/(Height-1);
            // Concentrate samples near the horizon and the narrow forward scattering peak.
            float angle = MathF.PI*.5f*t*t;
            var (y,r) = MathF.SinCos(angle);
            for (int col=0;col<Width;col++)
            {
                float u = (float)col/(Width-1);
                var (z,x) = MathF.SinCos(MathF.PI*u*u);
                var rgb = a.Radiance(new(r*x,y,r*z),light,altitude);
                int i = 4*(row*Width+col);
                values[i]=rgb.X;
                values[i+1]=rgb.Y;
                values[i+2]=rgb.Z;
                values[i+3]=1;
            }
        });
        _last = signature;
        _map.Touch();
        return _map;
    }
}
