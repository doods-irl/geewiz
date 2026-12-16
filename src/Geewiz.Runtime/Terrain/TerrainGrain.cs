namespace Geewiz;

/// <summary>A repeatable 2.4 metre patch. Red is loose soil relief, green is fractured
/// stone and blue is dry thatch. Store linear data for filtering through the mip chain.</summary>
public static class TerrainGrain
{
    const string Name = "builtin:terrain-grain";
    static readonly Lazy<Texture> Image = new(Build);
    public static string Key
    {
        get
        {
            Textures.AddEmbedded(Name,Image.Value);
            return Name;
        }
    }

    static Texture Build()
    {
        const int n = 512;
        var random = new Random(4738);
        var pixels = new byte[n*n*4];
        var lattice = new float[n*n];
        for (int i=0;i<lattice.Length;i++) lattice[i] = random.NextSingle()-.5f;
        static int Index(int x,int y) => (y & (n-1))*n + (x & (n-1));
        static byte Pack(float v) => (byte)Math.Clamp(v*255,0,255);
        float Noise(float x,float y,int period)
        {
            int i=(int)MathF.Floor(x), j=(int)MathF.Floor(y), mask=period-1;
            float a=x-i,b=y-j;
            a*=a*(3-2*a);
            b*=b*(3-2*b);
            float Row(int r) => Maths.Lerp(lattice[(r&mask)*n+(i&mask)],lattice[(r&mask)*n+((i+1)&mask)],a);
            return Maths.Lerp(Row(j),Row(j+1),b);
        }
        for (int y=0;y<n;y++)
            for (int x=0;x<n;x++)
            {
                int i=Index(x,y);
                float a=Noise(x/32f,y/32f,16);
                float b=Noise(y/8f+23,x/8f+15,64);
                float c=Noise(x/2f,y/2f,256);
                float joint=Noise((x+y)/64f+b*.17f,(y-x)/64f+a*.34f,8);
                float split=1-Maths.SmoothStep(.002f,.027f,Math.Abs(joint));
                float grit=.39f*c+.32f*lattice[i];
                pixels[i*4]=Pack(.49f+.31f*a+.39f*b+grit);
                pixels[i*4+1]=Pack(.47f+Math.Abs(joint)*.42f+.23f*a+.3f*b+grit*.83f-.39f*split);
                pixels[i*4+3]=255;
            }
        // Short overlapping fibres and raised, asymmetric chips wrap across all four edges.
        for (int k=0;k<23000;k++)
        {
            bool fibre=k<18000;
            int x=random.Next(n),y=random.Next(n);
            var (s,c)=MathF.SinCos(random.NextSingle()*MathF.Tau);
            float length=1+random.NextSingle()*(fibre?10:4);
            float width=fibre?.72f:length*(.37f+.39f*random.NextSingle());
            int radius=(int)MathF.Ceiling(length);
            float value=random.NextSingle();
            for (int j=-radius;j<=radius;j++)
                for (int i=-radius;i<=radius;i++)
                {
                    float u=(i*c+j*s)/length, v=(j*c-i*s)/width;
                    float d=u*u+v*v;
                    if (d>=1) continue;
                    int p=Index(x+i,y+j)*4;
                    if (fibre) pixels[p+2]=Math.Max(pixels[p+2],Pack((1-d)*(.4f+.6f*value)));
                    else pixels[p]=Pack(.46f+.37f*value-.36f*d-.16f*v);
                }
        }
        return new Texture(Name,n,n,pixels);
    }
}
