namespace Geewiz;

/// <summary>Runs the vehicle parts each fixed physics step: cars set what their tyres are asked to do, tyres push the bodies, bullets fly.</summary>
public static class Vehicles
{
    /// <summary>Called by the engine before each physics step, after scripts' FixedUpdate (so scripts can set controls first).</summary>
    public static void Step(Scene scene, float dt)
    {
        var cars = new List<Car>();
        var tyres = new List<Tyre>();
        var bullets = new List<Bullet>();
        var floaters = new List<Buoyant>();
        var seas = new List<Water>();
        var (breakable, remains, charges) = (new List<Breakable>(), new List<BrokenRemains>(), new List<Explosive>());
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var component in entity.Components)
                switch (component)
                {
                    case Car { Enabled: true } car: cars.Add(car); break;
                    case Tyre { Enabled: true } tyre: tyres.Add(tyre); break;
                    case Bullet { Enabled: true } bullet: bullets.Add(bullet); break;
                    case Buoyant { Enabled: true } floater: floaters.Add(floater); break;
                    case Water { Enabled: true } water: seas.Add(water); break;
                    case Breakable { Enabled: true } thing: breakable.Add(thing); break;
                    case BrokenRemains rest: remains.Add(rest); break;
                    case Explosive { Enabled: true } charge: charges.Add(charge); break;
                }
        }
        foreach (var car in cars) car.Step(dt);
        foreach (var tyre in tyres) tyre.Step(dt);
        foreach (var bullet in bullets) bullet.Step(dt);
        if (floaters.Count > 0)
        {
            using var timed = Profiler.Scope("Buoyancy");
            var waters = WaterSurface.Collect(scene);                       // once, not for every floating body
            foreach (var floater in floaters) floater.Step(dt, waters);
        }
        using (Profiler.Scope("Wakes"))
            foreach (var water in seas) water.StepWake(floaters, dt);
        Bullet.Tidy();
        FellableTrees.Step(scene, dt);
        BreakState.Step(scene, breakable, remains, charges, dt);
    }
}
