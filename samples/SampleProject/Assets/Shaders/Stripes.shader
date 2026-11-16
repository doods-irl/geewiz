// A project shader: edit and save, and objects using it update straight away.
shader "Stripes"
description "Lit, with stripes that scroll over time."

properties {
    color Color = #3d8be8
    color Stripe = #f2f2f2
    float Width = 0.25  range 0.05..1  tooltip "Stripe spacing, in metres"
    float Speed = 0.5  range -4..4  tooltip "Metres per second; negative scrolls the other way"
    float Tilt = 1  range 0..1  tooltip "0 for horizontal stripes, 1 for diagonal"
}

surface {
    float along = WorldPosition.y + WorldPosition.x * Tilt + Time * Speed;
    float stripe = step(0.5, fract(along / Width));
    vec3 albedo = mix(Color.rgb, Stripe.rgb, stripe);
    return vec4(Lit(albedo) + LightColor * Specular(0.5) * 0.3, Color.a);
}
