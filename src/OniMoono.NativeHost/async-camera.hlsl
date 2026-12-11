// The display snapshot has world and sky above HUD and hover widgets.
// Separation shaders read the shared input with its additional reference images.
cbuffer Frame : register(b0) {
    float4 worldPixels, dimensions;
    float2 region;
    float borderStrength, originalWorld;
    float4 borderRect, pointer, worldUV, firstUV, secondUV, pointerBounds, thirdUV;
    // The world cache (storeCache, cached): cacheRect maps a pixel to the cache's world pixels
    // (a stored picture's top-left and size there); cacheInfo is the cache's size (0: none),
    // its epoch and the seam's width in screen pixels.
    float4 cacheRect, cacheInfo;
}
Texture2D snapshot : register(t0);
Texture2D colony : register(t1);
Texture2D firstPhoto : register(t2);
Texture2D secondPhoto : register(t3);
Texture2D foreground : register(t4);
Texture2D currentKey : register(t5);
Texture2D warning : register(t6);
Texture2D thirdPhoto : register(t7);
Texture2D cache : register(t8);
Texture2D<uint> cacheStamp : register(t9);
SamplerState repeatSampler : register(s1);
SamplerState linearClamp : register(s0);
float4 vertex(uint id : SV_VertexID) : SV_Position {
    return float4(id == 1 ? 3 : -1, id == 2 ? -3 : 1, 0, 1);
}
// On a fully covered pixel changing the backdrop has no effect; on open sky
// it has the full effect. Sample both real game renders at identical pixel centers.
float4 calibrate(float4 p : SV_Position) : SV_Target {
    // The wider colony photograph has its own lighting. Calibrate only from the
    // live camera stack, whose reference clears to white before color grading.
    float3 hi=1;
    int votes=0;
    [loop] for (int y=0; y<10; ++y) {
        // The source addresses in a row are independent. Issue those reads
        // together while keeping the marker votes in their original order.
        [unroll] for (int x=0; x<16; ++x) {
            int2 at = int2((float2(x+.5,y+.5)/float2(16,10))*region.xy);
            float3 a = snapshot.Load(int3(at,0)).rgb;
            float3 b = snapshot.Load(int3(at+int2(region.x,2*region.y),0)).rgb;
            float3 sky = snapshot.Load(int3(at+int2(region.x,0),0)).rgb;
            if (any(abs(a-sky) > 1./255) || any(b-a < .37)) continue;
            if (!votes) hi=b;
            votes += all(b==hi) ? 1 : -1;
        }
    }
    return float4(p.x<1 ? 0 : (votes ? hi : 1),1);
}
// A change of backdrop must account for the difference in each channel with
// measurable contrast. Unrelated color changes are foreground information.
float transmission(float3 difference, float3 gain) {
    float contrast = dot(gain,gain);
    if (contrast <= 3./(255*255)) return 0;
    float t = saturate(dot(difference,gain)/contrast);
    float3 upper = (difference*sign(gain) + 2./255)/max(abs(gain),1./255);
    upper = lerp(1,upper,step(4./255,abs(gain)));
    return saturate(min(t,min(upper.r,min(upper.g,upper.b))));
}
float4 coverage(float3 a, float3 b) {
    float3 lo=currentKey.Load(int3(0,0,0)).rgb;
    float3 gain=currentKey.Load(int3(1,0,0)).rgb-lo;
    float t=transmission(b-a,gain);
    if (t<.012) return float4(a,1);
    if (t>.988) return 0;
    return float4(saturate(a-t*lo),1-t);
}
float4 overlayCoverage(float3 a, float4 worldOnly, float4 sky) {
    // When the compositor chooses a sky object's material color, it replaces the
    // cell tint underneath that object. The same geometry with no sky still gives
    // the true world reference (including structures and transparent annotations).
    float3 reference = worldOnly.rgb;
    float material = pointer.w >= 6 ? sky.a : 0;
    float3 light = sky.rgb - material*reference;
    // The live frame is ONI's final color; the matching reference is the
    // same camera stack with just the starfield and orbital artwork removed.
    // Fit the transmitted light at this pixel; preserve its measured color
    // as a residual, including the overlay's color correction and shading.
    float t = saturate(dot(a-reference,light) / max(dot(light,light),1./(255*255)));
    // In dim starlight a few color steps can look like substantial occlusion.
    // Prefer the world's recorded coverage when it explains the game pixel to
    // within three 8-bit steps. Later cameras and tools can still cover it.
    float exposed = 1-worldOnly.a;
    if (pointer.w >= 6 && material == 0 && t > 0 && exposed > t &&
        all(abs(a - (reference + exposed*sky.rgb)) < 3.5/255)) t = exposed;
    // Keep the residual representable in UNORM, also for color-tinted effects.
    float3 limit = (a + (1 - step(.5/255,sky.rgb))) / max(sky.rgb,1./255);
    t = min(t,min(limit.r,min(limit.g,limit.b)));
    if (material == 0) return float4(saturate(a - t*sky.rgb),1-t);
    // Orbital material replaces the cell color. Its own shading cannot tell us
    // the color hidden behind it. The world-only render measured that directly.
    return float4(reference,1-t);
}
// Replace only light present in ONI's real frame. Against the white reference
// the measured change must agree across the channels that distinguish white
// from this sky. A colored effect or unmatched draw cannot by itself prove
// that the background is visible.
float4 liveCoverage(float3 live, float3 white, float3 sky, float3 key) {
    float t = transmission(white-live,key-sky);
    // Keep the premultiplied foreground representable even when a material
    // filters individual channels or the source was clipped to the display range.
    float3 limit = (live + (1-step(.5/255,sky)))/max(sky,1./255);
    t = min(t,min(limit.r,min(limit.g,limit.b)));
    return float4(saturate(live-t*sky),1-t);
}
float4 separateSky(int2 at, float3 a, float4 reference) {
    float4 color = 0;
    if (pointer.w >= 4) {
        float4 sky = snapshot.Load(int3(at+int2(region.x,0),0));
        color = overlayCoverage(a,reference,sky);
    }
    else color = liveCoverage(a,reference.rgb,snapshot.Load(int3(at+int2(region.x,0),0)).rgb,
                              currentKey.Load(int3(1,0,0)).rgb);
    return color;
}
float4 separate(float4 p : SV_Position) : SV_Target {
    int2 at = int2(p.xy);
    float3 a = snapshot.Load(int3(at,0)).rgb;
    if (pointer.w < 2) return float4(a,1);
    return separateSky(at, a, snapshot.Load(int3(at+int2(region.x,2*region.y),0)));
}
float4 separateHistory(float4 p : SV_Position) : SV_Target {
    int2 at = int2(p.xy);
    int row = (int)(p.y * worldPixels.w / region.y);
    if (pointer.w < 2) return float4(snapshot.Load(int3(at.x+(int)region.x,row,0)).rgb,1);
    int2 raw = int2(at.x, (int)region.y * 3 + row);
    return separateSky(at, snapshot.Load(int3(raw,0)).rgb, snapshot.Load(int3(raw+int2(region.x,0),0)));
}
// The guard's (and the lead's) two references: the dark one from borderRect.xy, the light one
// borderRect.zw further, the isolated sky (overlays, the guard) half a picture down.
float4 separateGuard(float4 p : SV_Position) : SV_Target {
    int2 at = int2(borderRect.xy) + int2(p.xy);
    int2 size = int2(region.xy * .5);
    float3 a = snapshot.Load(int3(at,0)).rgb;
    float4 reference = snapshot.Load(int3(at+int2(borderRect.zw),0));
    if (pointer.w < 4) return coverage(a,reference.rgb);
    return overlayCoverage(a,reference,snapshot.Load(int3(at+int2(0,size.y),0)));
}
float4 updateColony(float4 p : SV_Position) : SV_Target {
    float2 pos = (p.xy - worldPixels.xy) * worldPixels.zw;
    pos.y = region.y - pos.y;
    return foreground.SampleLevel(linearClamp, clamp(pos, .5, region.xy - .5) / region.xy, 0);
}
float4 sampleWorld(Texture2D photo, float2 uv, int2 screen, float skyMode) {
    float4 world = photo.SampleLevel(linearClamp,uv,0);
    [branch] if (skyMode >= 6 && world.a > 0 && world.a < 1) {
        float4 sky = snapshot.Load(int3(screen+int2(region.x,0),0));
        [branch] if (sky.a > 0) {
            float3 covered = world.rgb * world.a;
            uint width, height;
            photo.GetDimensions(width,height);
            float2 f = frac(uv * float2(width,height) - .5);
            // Filtering color and opacity independently lets a covered cell tint
            // the adjacent building. Only mixed edges over sky material need the
            // four colors weighted by each texel's own opacity.
            [branch] if (any(min(f,1-f) > .5/256)) {
                float4 alpha = photo.GatherAlpha(linearClamp,uv);
                [branch] if (any(alpha.xyz != alpha.w)) {
                    float4 weights = alpha * float4(1-f.x,f.x,f.x,1-f.x) * float4(f.y,f.y,1-f.y,1-f.y);
                    covered = float3(dot(weights,photo.GatherRed(linearClamp,uv)),
                        dot(weights,photo.GatherGreen(linearClamp,uv)),dot(weights,photo.GatherBlue(linearClamp,uv)));
                }
            }
            world.rgb = lerp(world.rgb,covered,sky.a);
        }
        world = float4(world.rgb+(1-world.a)*sky.rgb,1);
    }
    return world;
}
// The world cache: a wrap-around image a few screens wide in world space at the game
// frames' pixel density, written by each frame (storeCache). A texel's stamp says which
// wrap of the world it holds and in which epoch (cleared on a new world, overlay or zoom).
uint cacheKey(float2 at) {
    int2 wrap = int2(floor(at / cacheInfo.xy));
    return uint(wrap.x & 15) | uint(wrap.y & 15) << 4 | (uint(cacheInfo.z) & 255) << 8;
}
bool cached(float2 at) {
    int2 t = int2(at - cacheInfo.xy * floor(at / cacheInfo.xy));
    return cacheStamp.Load(int3(t, 0)) == cacheKey(at);
}
struct CacheOut { float4 color : SV_Target0; uint stamp : SV_Target1; };
CacheOut storeCache(float4 p : SV_Position) {
    // The wrap of this texel nearest the picture, inside it or not at all.
    float2 at = p.xy + cacheInfo.xy * round((cacheRect.xy + cacheRect.zw * .5 - p.xy) / cacheInfo.xy);
    float2 uv = (at - cacheRect.xy) / cacheRect.zw;
    if (any(uv < 0) || any(uv >= 1)) discard;
    CacheOut o;
    o.color = firstPhoto.SampleLevel(linearClamp, uv, 0);
    o.stamp = cacheKey(at);
    return o;
}
// The fill under real pixels: the photographs, then the colony's.
float4 fill(float2 xy, float2 c, float skyMode, out bool found) {
    float2 a = firstUV.xy + xy * firstUV.zw;
    float2 b = secondUV.xy + xy * secondUV.zw;
    float2 third = thirdUV.xy + xy * thirdUV.zw;
    float4 world = 0;
    found = true;
    if (all(a >= 0) && all(a <= 1)) world = sampleWorld(firstPhoto,a,int2(xy),skyMode);
    else if (all(b >= 0) && all(b <= 1)) world = sampleWorld(secondPhoto,b,int2(xy),skyMode);
    else if (all(third >= 0) && all(third <= 1)) world = sampleWorld(thirdPhoto,third,int2(xy),skyMode);
    else if (((int)pointer.w & 1) && all(c >= 0) && all(c <= 1)) world = sampleWorld(colony,c,int2(xy),skyMode);
    else found = false;
    return world;
}
float4 pixel(float4 p : SV_Position) : SV_Target {
    float2 pos = worldPixels.xy + p.xy * worldPixels.zw;
    float2 c = worldUV.xy + p.xy * worldUV.zw;
    // The projected world limits apply to all sky transmission, including transparent
    // photographs. ONI leaves space open above the asteroid and black below and beside it.
    float skyMode = c.x >= 0 && c.x <= 1 && c.y >= 0 ? pointer.w : 0;
    float4 world = 0;
    float seam = cacheInfo.w;
    [branch] if (originalWorld)
        world = float4(snapshot.Load(int3(int2(p.xy),0)).rgb,1);
    else {
        bool inFrame = all(pos >= .5) && all(pos <= region.xy-.5);
        // Screen pixels to the game frame's edge.
        float2 edges = min(pos, region.xy - pos) / worldPixels.zw;
        float edge = inFrame ? min(edges.x, edges.y) : 0;
        float4 frame = inFrame ? sampleWorld(foreground,pos/region.xy,int2(p.xy),skyMode) : 0;
        [branch] if (inFrame && edge >= seam) world = frame;
        else {
            // Real pixels from the cache, else the fill; where real pixels meet the fill, they
            // blend over the seam's width.
            float2 at = cacheRect.xy + p.xy * cacheRect.zw;
            bool hit = cacheInfo.x > 0 && cached(at);
            bool found;
            float4 under = fill(p.xy, c, skyMode, found);
            float4 behind = under;
            [branch] if (hit) {
                float4 stored = cache.SampleLevel(repeatSampler, at / cacheInfo.xy, 0);
                // As sampleWorld: a mixed edge over sky material takes the sky behind it.
                [branch] if (skyMode >= 6 && stored.a > 0 && stored.a < 1) {
                    float4 sky = snapshot.Load(int3(int2(p.xy)+int2(region.x,0),0));
                    if (sky.a > 0) stored = float4(stored.rgb + (1-stored.a)*sky.rgb, 1);
                }
                float weight = 1;
                [branch] if (found && seam > 0) {
                    // The share of the cache around, at the seam's width.
                    float r = seam * length(cacheRect.zw) * .7071, inside = 0;
                    [unroll] for (int k = 0; k < 8; ++k) {
                        float angle = k * .7853982;
                        inside += cached(at + r * float2(cos(angle), sin(angle))) ? 1 : 0;
                    }
                    weight = smoothstep(.5, 1, inside / 8);
                }
                behind = lerp(under, stored, weight);
            }
            if (inFrame) world = hit || !found ? frame : lerp(behind, frame, smoothstep(0, seam, edge));
            else world = behind;
        }
    }
    if (skyMode >= 2 && world.a < 1)
    {
        float4 sky = snapshot.Load(int3(int2(p.xy)+int2((int)region.x,0),0));
        float transmission = 1-world.a;
        float material = skyMode >= 6 ? sky.a : 0;
        world.rgb = world.rgb * (1-transmission*material) + transmission*sky.rgb;
    }
    if (borderStrength > 0 && (any(p.xy < borderRect.xy) || any(p.xy > borderRect.zw))) {
        // LightBufferCompositor tiles ONI's warning artwork four times across the screen.
        float2 uv = float2(p.x, dimensions.y-p.y) * (4/dimensions.x) * (1+1/dimensions.xy);
        float mark = saturate(warning.SampleLevel(repeatSampler,uv,0).a * borderStrength);
        world.r += mark;
    }
    float4 hud = snapshot.Load(int3(int2(p.xy) + int2(0, (int)region.y), 0));
    if (pointer.z) {
        int2 q = int2(p.xy) - int2(pointer.xy);
        if (all(q >= int2(pointerBounds.xy)) && all(q < int2(pointerBounds.zw))) {
            float4 tip = snapshot.Load(int3(q + int2(region), 0));
            hud = tip + hud * (1 - tip.a);
        }
    }
    return float4(hud.rgb + world.rgb * (1 - hud.a), 1);
}
