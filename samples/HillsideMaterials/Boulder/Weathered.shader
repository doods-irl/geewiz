shader "Weathered"
properties {
    texture Texture = white
    texture NormalMap = #8080ff
    texture Packed = white
    texture Ground = white
    texture Turf = white
    texture Soil = white
    float GroundSize = 200
    color Color = #e5e5df
}
surface {
    ApplyNormalMap(NormalMap, 1.0);
    float cavity = mix(.56,1.0,Packed.r);
    float grey = dot(Texture.rgb,vec3(.28,.59,.13));
    vec3 limestone = grey * vec3(1.07,1.04,1.0);
    vec3 stone = mix(Texture.rgb,limestone,.62) * Color.rgb * cavity * 1.14;
    if (textureSize(t_Ground,0).x>1) {
        vec2 groundUV = WorldPosition.xz/GroundSize+.5;
        vec3 data = textureLod(t_Ground,groundUV,0.0).rgb;
        float gap = WorldPosition.y - dot(data.rg,vec2(255.0,255.0/256.0));
        vec2 metres = WorldPosition.xz+GroundSize*.5;
        vec3 moss = texture(t_Turf,metres/2.51).rgb*vec3(.91,1.13,.79);
        vec3 soil = texture(t_Soil,metres/3.15).rgb*vec3(1.04,.94,.8);
        float skirt = 1.0-smoothstep(.01,.23+.22*Normal.y+.15*Packed.r,gap+.14*(grey-.45));
        stone = mix(stone,mix(soil,moss,data.b),.79*skirt)*(1.0-.21*skirt);
    }
    return vec4(PBR(stone,0.0,clamp(1.0-Packed.g,.04,.64),vec3(0.0)),1.0);
}
