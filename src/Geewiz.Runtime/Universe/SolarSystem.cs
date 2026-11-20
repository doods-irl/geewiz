namespace Geewiz;

/// <summary>Earth's Solar System at real scale, with NASA/JPL 1800–2050 analytic planet orbits.</summary>
public static class SolarSystem
{
    const double E24 = 1e24;

    public static UniverseModel Create()
    {
        var u = new UniverseModel();
        var sun = u.Add(Body("sun", "Sun", CelestialKind.Star, 695700, 1.9885e30, 609.12, 7.25, .000001, temperature: 5772, luminosity: 1));

        var mercury = Planet(u, sun, "mercury", "Mercury", CelestialKind.TerrestrialPlanet, 2439.5, .33010 * E24, 1407.6, .034, .088,
            H(.38709927,.00000037,.20563593,.00001906,7.00497902,-.00594749,252.25032350,149472.67411175,77.45779628,.16047689,48.33076593,-.12534081));
        var venus = Planet(u, sun, "venus", "Venus", CelestialKind.TerrestrialPlanet, 6052, 4.8673 * E24, -5832.5, 177.36, .77,
            H(.72333566,.00000390,.00677672,-.00004107,3.39467605,-.00078890,181.97909950,58517.81538729,131.60246718,.00268329,76.67984255,-.27769418));
        var lunar = new LunarOrbit();
        var earthBary = H(1.00000261,.00000562,.01671123,-.00004392,-.00001531,-.01294668,100.46457166,35999.37244981,102.93768193,.32327364,0,0);
        var earth = Planet(u, sun, "earth", "Earth", CelestialKind.TerrestrialPlanet, 6378.137, 5.9722 * E24, 23.9345, 23.4393, .306,
            new EarthOrbit(earthBary, lunar), polar: 6356.752, poleRa: 0, poleDec: 90);
        u.Add(Body("moon", "Moon", CelestialKind.Moon, 1737.4, .07346 * E24, 655.72, 6.68, .11, lunar), earth);

        var mars = Planet(u, sun, "mars", "Mars", CelestialKind.TerrestrialPlanet, 3396.2, .64169 * E24, 24.6229, 25.19, .25,
            H(1.52371034,.00001847,.09339410,.00007882,1.84969142,-.00813131,-4.55343205,19140.30268499,-23.94362959,.44441088,49.55953891,-.29257343), polar: 3376.2);
        Moon(u,mars,"phobos","Phobos",11.1,1.066e16,9376,.0151,1.08,0,.31891);
        Moon(u,mars,"deimos","Deimos",6.2,1.48e15,23463,.0002,1.79,0,1.26244);
        var jupiter = Planet(u, sun, "jupiter", "Jupiter", CelestialKind.GasGiant, 71492, 1898.13 * E24, 9.925, 3.13, .503,
            H(5.20288700,-.00011607,.04838624,-.00013253,1.30439695,-.00183714,34.39644051,3034.74612775,14.72847983,.21252668,100.47390909,.20469106), polar: 66854);
        Moon(u,jupiter,"io","Io",1821.6,8.9319e22,421700,.0041,.05,203.4889538,1.769138);
        Moon(u,jupiter,"europa","Europa",1560.8,4.7998e22,671034,.009,.47,34.486663,3.551181);
        Moon(u,jupiter,"ganymede","Ganymede",2634.1,1.4819e23,1070412,.0013,.2,63.55223,7.154553);
        Moon(u,jupiter,"callisto","Callisto",2410.3,1.0759e23,1882709,.0074,.28,298.8488,16.689018);

        var saturn = Planet(u, sun, "saturn", "Saturn", CelestialKind.GasGiant, 60268, 568.32 * E24, 10.656, 26.73, .342,
            H(9.53667594,-.00125060,.05386179,-.00050991,2.48599187,.00193609,49.95424423,1222.49362201,92.59887831,-.41897216,113.66242448,-.28867794), polar: 54364);
        u.Add(new CelestialBody { Id="saturn-rings",Name="Saturn's Rings",Kind=CelestialKind.Rings,InnerRadiusKm=66900,RadiusKm=140180,Orbit=new FixedOrbit() },saturn);
        Moon(u,saturn,"mimas","Mimas",198.2,3.749e19,185539,.0196,1.57,0,.942422);
        Moon(u,saturn,"enceladus","Enceladus",252.1,1.080e20,238037,.0047,.01,0,1.370218);
        Moon(u,saturn,"rhea","Rhea",763.8,2.307e21,527108,.001,.35,0,4.518212);
        Moon(u,saturn,"titan","Titan",2574.7,1.3452e23,1221870,.0288,.35,186.5855,15.945421);
        Moon(u,saturn,"iapetus","Iapetus",734.5,1.806e21,3560820,.0283,15.47,0,79.3215);

        var uranus = Planet(u, sun, "uranus", "Uranus", CelestialKind.IceGiant, 25559, 86.811 * E24, -17.24, 97.77, .3,
            H(19.18916464,-.00196176,.04725744,-.00004397,.77263783,-.00242939,313.23810451,428.48202785,170.95427630,.40805281,74.01692503,.04240589), polar: 24973);
        Moon(u,uranus,"miranda","Miranda",235.8,6.59e19,129390,.0013,4.34,0,1.413479);
        Moon(u,uranus,"ariel","Ariel",578.9,1.353e21,190900,.0012,.26,0,2.520379);
        Moon(u,uranus,"umbriel","Umbriel",584.7,1.172e21,266000,.0039,.13,0,4.144177);
        Moon(u,uranus,"titania","Titania",788.9,3.527e21,435910,.0011,.08,24,8.705872);
        Moon(u,uranus,"oberon","Oberon",761.4,3.014e21,583520,.0014,.07,0,13.463239);
        var neptune = Planet(u, sun, "neptune", "Neptune", CelestialKind.IceGiant, 24764, 102.409 * E24, 16.11, 28.32, .29,
            H(30.06992276,.00026291,.00859048,.00005105,1.77004347,.00035372,-55.12002969,218.45945325,44.96476227,-.32241464,131.78422574,-.00508664), polar: 24341);
        Moon(u,neptune,"triton","Triton",1353.4,2.14e22,354759,.000016,156.865,0,-5.876854);

        // Pluto is outside JPL's compact eight-planet table; these J2000 osculating elements are adequate for the engine catalogue.
        Planet(u,sun,"pluto","Pluto",CelestialKind.DwarfPlanet,1188.3,.01303*E24,-153.2928,119.61,.72,
            new KeplerOrbit(39.482, .2488, 17.14, 110.30, 224.07, 238.93, 90560));
        return u;
    }

    static CelestialBody Planet(UniverseModel u,CelestialBody sun,string id,string name,CelestialKind kind,double radius,double mass,double rotation,double tilt,double albedo,Orbit orbit,double polar=0,double poleRa=270,double poleDec=90) =>
        u.Add(Body(id,name,kind,radius,mass,rotation,tilt,albedo,orbit,polar:polar,poleRa:poleRa,poleDec:poleDec),sun);

    static void Moon(UniverseModel u,CelestialBody parent,string id,string name,double radius,double mass,double distance,double eccentricity,double inclination,double longitude,double period) =>
        u.Add(Body(id,name,CelestialKind.Moon,radius,mass,period*24,inclination,.1,new MoonOrbit(distance,eccentricity,inclination,longitude,period)),parent);

    static CelestialBody Body(string id,string name,CelestialKind kind,double radius,double mass,double rotation,double tilt,double albedo,Orbit? orbit=null,double polar=0,double poleRa=270,double poleDec=90,double temperature=0,double luminosity=0) =>
        new(){Id=id,Name=name,Kind=kind,RadiusKm=radius,PolarRadiusKm=polar,MassKg=mass,RotationHours=rotation,AxialTiltDegrees=tilt,BondAlbedo=albedo,Orbit=orbit,PoleRightAscensionDegrees=poleRa,PoleDeclinationDegrees=poleDec,TemperatureKelvin=temperature,LuminositySuns=luminosity};

    static HeliocentricOrbit H(double a,double ar,double e,double er,double i,double ir,double l,double lr,double p,double pr,double n,double nr) => new(a,ar,e,er,i,ir,l,lr,p,pr,n,nr);
}
