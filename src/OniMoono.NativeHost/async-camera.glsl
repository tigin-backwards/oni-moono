// The Linux async camera's shaders (async_camera_linux.c): async-camera.hlsl, the Windows
// display thread's, in GLSL for Vulkan. One file; each entry point is compiled with its macro
// (VERTEX, CALIBRATE, SEPARATE, HISTORY, GUARD, ATLAS, STORE, PIXEL) by build-async-camera-spirv.sh
// into async-camera-spirv.h. Keep the two in step: the math and the constants' layout are the
// same, binding N is HLSL's register tN, and the constants are push constants.
#version 450

#ifdef VERTEX
void main() {
    int id = gl_VertexIndex;
    gl_Position = vec4(id == 1 ? 3.0 : -1.0, id == 2 ? -3.0 : 1.0, 0.0, 1.0);
}
#else

layout(push_constant) uniform Frame {
    vec4 worldPixels, dimensions;
    vec2 region;
    float borderStrength, originalWorld;
    vec4 borderRect, pointer, worldUV, firstUV, secondUV, pointerBounds, thirdUV;
    vec4 cacheRect, cacheInfo;
};
layout(set = 0, binding = 0) uniform sampler2D snapshot;
layout(set = 0, binding = 1) uniform sampler2D colony;
layout(set = 0, binding = 2) uniform sampler2D firstPhoto;
layout(set = 0, binding = 3) uniform sampler2D secondPhoto;
layout(set = 0, binding = 4) uniform sampler2D foreground;
layout(set = 0, binding = 5) uniform sampler2D currentKey;
layout(set = 0, binding = 6) uniform sampler2D warning; // repeating
layout(set = 0, binding = 7) uniform sampler2D thirdPhoto;
layout(set = 0, binding = 8) uniform sampler2D cache; // repeating
layout(set = 0, binding = 9) uniform usampler2D cacheStamp;
layout(location = 0) out vec4 result;

vec4 load(sampler2D t, ivec2 at) { return texelFetch(t, at, 0); }

float transmission(vec3 difference, vec3 gain) {
    float contrast = dot(gain, gain);
    if (contrast <= 3. / (255. * 255.)) return 0.;
    float t = clamp(dot(difference, gain) / contrast, 0., 1.);
    vec3 upper = (difference * sign(gain) + 2. / 255.) / max(abs(gain), vec3(1. / 255.));
    upper = mix(vec3(1.), upper, step(vec3(4. / 255.), abs(gain)));
    return clamp(min(t, min(upper.r, min(upper.g, upper.b))), 0., 1.);
}
vec4 coverage(vec3 a, vec3 b) {
    vec3 lo = load(currentKey, ivec2(0, 0)).rgb;
    vec3 gain = load(currentKey, ivec2(1, 0)).rgb - lo;
    float t = transmission(b - a, gain);
    if (t < .012) return vec4(a, 1.);
    if (t > .988) return vec4(0.);
    return vec4(clamp(a - t * lo, 0., 1.), 1. - t);
}
vec4 overlayCoverage(vec3 a, vec4 worldOnly, vec4 sky) {
    vec3 reference = worldOnly.rgb;
    float material = pointer.w >= 6. ? sky.a : 0.;
    vec3 light = sky.rgb - material * reference;
    float t = clamp(dot(a - reference, light) / max(dot(light, light), 1. / (255. * 255.)), 0., 1.);
    float exposed = 1. - worldOnly.a;
    if (pointer.w >= 6. && material == 0. && t > 0. && exposed > t &&
        all(lessThan(abs(a - (reference + exposed * sky.rgb)), vec3(3.5 / 255.)))) t = exposed;
    vec3 limit = (a + (1. - step(vec3(.5 / 255.), sky.rgb))) / max(sky.rgb, vec3(1. / 255.));
    t = min(t, min(limit.r, min(limit.g, limit.b)));
    if (material == 0.) return vec4(clamp(a - t * sky.rgb, 0., 1.), 1. - t);
    return vec4(reference, 1. - t);
}
vec4 liveCoverage(vec3 live, vec3 white, vec3 sky, vec3 key) {
    float t = transmission(white - live, key - sky);
    vec3 limit = (live + (1. - step(vec3(.5 / 255.), sky))) / max(sky, vec3(1. / 255.));
    t = min(t, min(limit.r, min(limit.g, limit.b)));
    return vec4(clamp(live - t * sky, 0., 1.), 1. - t);
}
vec4 separateSky(ivec2 at, vec3 a, vec4 reference) {
    if (pointer.w >= 4.) return overlayCoverage(a, reference, load(snapshot, at + ivec2(region.x, 0)));
    return liveCoverage(a, reference.rgb, load(snapshot, at + ivec2(region.x, 0)).rgb, load(currentKey, ivec2(1, 0)).rgb);
}

#ifdef CALIBRATE
void main() {
    vec3 hi = vec3(1.);
    int votes = 0;
    for (int y = 0; y < 10; ++y) {
        for (int x = 0; x < 16; ++x) {
            ivec2 at = ivec2((vec2(x + .5, y + .5) / vec2(16., 10.)) * region.xy);
            vec3 a = load(snapshot, at).rgb;
            vec3 b = load(snapshot, at + ivec2(region.x, 2. * region.y)).rgb;
            vec3 sky = load(snapshot, at + ivec2(region.x, 0)).rgb;
            if (any(greaterThan(abs(a - sky), vec3(1. / 255.))) || any(lessThan(b - a, vec3(.37)))) continue;
            if (votes == 0) hi = b;
            votes += all(equal(b, hi)) ? 1 : -1;
        }
    }
    result = vec4(gl_FragCoord.x < 1. ? vec3(0.) : (votes != 0 ? hi : vec3(1.)), 1.);
}
#endif

#ifdef SEPARATE
void main() {
    ivec2 at = ivec2(gl_FragCoord.xy);
    vec3 a = load(snapshot, at).rgb;
    if (pointer.w < 2.) { result = vec4(a, 1.); return; }
    result = separateSky(at, a, load(snapshot, at + ivec2(region.x, 2. * region.y)));
}
#endif

#ifdef HISTORY
void main() {
    ivec2 at = ivec2(gl_FragCoord.xy);
    int row = int(gl_FragCoord.y * worldPixels.w / region.y);
    if (pointer.w < 2.) { result = vec4(load(snapshot, ivec2(at.x + int(region.x), row)).rgb, 1.); return; }
    ivec2 raw = ivec2(at.x, int(region.y) * 3 + row);
    result = separateSky(at, load(snapshot, raw).rgb, load(snapshot, raw + ivec2(region.x, 0)));
}
#endif

#ifdef GUARD
// The guard's (and the lead's) two references: the dark one from borderRect.xy, the light one
// borderRect.zw further, the isolated sky (overlays, the guard) half a picture down.
void main() {
    ivec2 at = ivec2(borderRect.xy) + ivec2(gl_FragCoord.xy);
    ivec2 size = ivec2(region.xy * .5);
    vec3 a = load(snapshot, at).rgb;
    vec4 reference = load(snapshot, at + ivec2(borderRect.zw));
    if (pointer.w < 4.) { result = coverage(a, reference.rgb); return; }
    result = overlayCoverage(a, reference, load(snapshot, at + ivec2(0, size.y)));
}
#endif

#ifdef ATLAS
void main() {
    vec2 pos = (gl_FragCoord.xy - worldPixels.xy) * worldPixels.zw;
    pos.y = region.y - pos.y;
    result = textureLod(foreground, clamp(pos, vec2(.5), region.xy - .5) / region.xy, 0.);
}
#endif

uint cacheKey(vec2 at) {
    ivec2 wrap = ivec2(floor(at / cacheInfo.xy));
    return uint(wrap.x & 15) | uint(wrap.y & 15) << 4 | (uint(cacheInfo.z) & 255u) << 8;
}
bool cached(vec2 at) {
    ivec2 t = ivec2(at - cacheInfo.xy * floor(at / cacheInfo.xy));
    return texelFetch(cacheStamp, t, 0).r == cacheKey(at);
}

#ifdef STORE
layout(location = 1) out uint stamp;
void main() {
    vec2 p = gl_FragCoord.xy;
    vec2 at = p + cacheInfo.xy * round((cacheRect.xy + cacheRect.zw * .5 - p) / cacheInfo.xy);
    vec2 uv = (at - cacheRect.xy) / cacheRect.zw;
    if (any(lessThan(uv, vec2(0.))) || any(greaterThanEqual(uv, vec2(1.)))) discard;
    result = textureLod(firstPhoto, uv, 0.);
    stamp = cacheKey(at);
}
#endif

#ifdef PIXEL
// HLSL's GetDimensions and Gather* on one of the photographs, picked by index: GLSL takes no
// sampler as a function argument that is then sampled with textureGather in every compiler.
#define SAMPLE_WORLD(photo, uv, screen, skyMode, world) { \
    world = textureLod(photo, uv, 0.); \
    if (skyMode >= 6. && world.a > 0. && world.a < 1.) { \
        vec4 sky_ = load(snapshot, screen + ivec2(region.x, 0)); \
        if (sky_.a > 0.) { \
            vec3 covered = world.rgb * world.a; \
            vec2 f = fract(uv * vec2(textureSize(photo, 0)) - .5); \
            if (any(greaterThan(min(f, 1. - f), vec2(.5 / 256.)))) { \
                vec4 alpha = textureGather(photo, uv, 3); \
                if (any(notEqual(alpha.xyz, alpha.www))) { \
                    vec4 weights = alpha * vec4(1. - f.x, f.x, f.x, 1. - f.x) * vec4(f.y, f.y, 1. - f.y, 1. - f.y); \
                    covered = vec3(dot(weights, textureGather(photo, uv, 0)), dot(weights, textureGather(photo, uv, 1)), \
                        dot(weights, textureGather(photo, uv, 2))); \
                } \
            } \
            world.rgb = mix(world.rgb, covered, sky_.a); \
        } \
        world = vec4(world.rgb + (1. - world.a) * sky_.rgb, 1.); \
    } }

// The fill under real pixels: the photographs, then the colony's.
vec4 fill(vec2 p, vec2 c, float skyMode, out bool found) {
    ivec2 screen = ivec2(p);
    vec2 a = firstUV.xy + p * firstUV.zw;
    vec2 b = secondUV.xy + p * secondUV.zw;
    vec2 third = thirdUV.xy + p * thirdUV.zw;
    vec4 world = vec4(0.);
    found = true;
    if (all(greaterThanEqual(a, vec2(0.))) && all(lessThanEqual(a, vec2(1.)))) SAMPLE_WORLD(firstPhoto, a, screen, skyMode, world)
    else if (all(greaterThanEqual(b, vec2(0.))) && all(lessThanEqual(b, vec2(1.)))) SAMPLE_WORLD(secondPhoto, b, screen, skyMode, world)
    else if (all(greaterThanEqual(third, vec2(0.))) && all(lessThanEqual(third, vec2(1.)))) SAMPLE_WORLD(thirdPhoto, third, screen, skyMode, world)
    else if ((int(pointer.w) & 1) != 0 && all(greaterThanEqual(c, vec2(0.))) && all(lessThanEqual(c, vec2(1.)))) SAMPLE_WORLD(colony, c, screen, skyMode, world)
    else found = false;
    return world;
}

void main() {
    vec2 p = gl_FragCoord.xy;
    ivec2 screen = ivec2(p);
    vec2 pos = worldPixels.xy + p * worldPixels.zw;
    vec2 c = worldUV.xy + p * worldUV.zw;
    float skyMode = c.x >= 0. && c.x <= 1. && c.y >= 0. ? pointer.w : 0.;
    vec4 world = vec4(0.);
    float seam = cacheInfo.w;
    if (originalWorld != 0.)
        world = vec4(load(snapshot, screen).rgb, 1.);
    else {
        bool inFrame = all(greaterThanEqual(pos, vec2(.5))) && all(lessThanEqual(pos, region.xy - .5));
        vec2 edges = min(pos, region.xy - pos) / worldPixels.zw;
        float edge = inFrame ? min(edges.x, edges.y) : 0.;
        vec4 frame = vec4(0.);
        if (inFrame) SAMPLE_WORLD(foreground, pos / region.xy, screen, skyMode, frame)
        if (inFrame && edge >= seam) world = frame;
        else {
            vec2 at = cacheRect.xy + p * cacheRect.zw;
            bool hit = cacheInfo.x > 0. && cached(at);
            bool found;
            vec4 under = fill(p, c, skyMode, found);
            vec4 behind = under;
            if (hit) {
                vec4 stored = textureLod(cache, at / cacheInfo.xy, 0.);
                if (skyMode >= 6. && stored.a > 0. && stored.a < 1.) {
                    vec4 sky = load(snapshot, screen + ivec2(int(region.x), 0));
                    if (sky.a > 0.) stored = vec4(stored.rgb + (1. - stored.a) * sky.rgb, 1.);
                }
                float weight = 1.;
                if (found && seam > 0.) {
                    float r = seam * length(cacheRect.zw) * .7071, inside = 0.;
                    for (int k = 0; k < 8; ++k) {
                        float angle = float(k) * .7853982;
                        inside += cached(at + r * vec2(cos(angle), sin(angle))) ? 1. : 0.;
                    }
                    weight = smoothstep(.5, 1., inside / 8.);
                }
                behind = mix(under, stored, weight);
            }
            if (inFrame) world = hit || !found ? frame : mix(behind, frame, smoothstep(0., seam, edge));
            else world = behind;
        }
    }
    if (skyMode >= 2. && world.a < 1.) {
        vec4 sky = load(snapshot, screen + ivec2(int(region.x), 0));
        float through = 1. - world.a;
        float material = skyMode >= 6. ? sky.a : 0.;
        world.rgb = world.rgb * (1. - through * material) + through * sky.rgb;
    }
    if (borderStrength > 0. && (any(lessThan(p, borderRect.xy)) || any(greaterThan(p, borderRect.zw)))) {
        vec2 uv = vec2(p.x, dimensions.y - p.y) * (4. / dimensions.x) * (1. + 1. / dimensions.xy);
        float mark = clamp(textureLod(warning, uv, 0.).a * borderStrength, 0., 1.);
        world.r += mark;
    }
    vec4 hud = load(snapshot, screen + ivec2(0, int(region.y)));
    if (pointer.z != 0.) {
        ivec2 q = screen - ivec2(pointer.xy);
        if (all(greaterThanEqual(q, ivec2(pointerBounds.xy))) && all(lessThan(q, ivec2(pointerBounds.zw)))) {
            vec4 tip = load(snapshot, q + ivec2(region));
            hud = tip + hud * (1. - tip.a);
        }
    }
    result = vec4(hud.rgb + world.rgb * (1. - hud.a), 1.);
}
#endif
#endif
