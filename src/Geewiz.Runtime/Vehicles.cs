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
        foreach (var entity in scene.All())
        {
            if (!entity.IsActiveInHierarchy()) continue;
            foreach (var component in entity.Components)
                switch (component)
                {
                    case Car { Enabled: true } car: cars.Add(car); break;
                    case Tyre { Enabled: true } tyre: tyres.Add(tyre); break;
                    case Bullet { Enabled: true } bullet: bullets.Add(bullet); break;
                }
        }
        foreach (var car in cars) car.Step(dt);
        foreach (var tyre in tyres) tyre.Step(dt);
        foreach (var bullet in bullets) bullet.Step(dt);
        Bullet.Tidy();
    }
}
