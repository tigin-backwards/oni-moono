using UnityEngine;

namespace OniMoono.Engine.Particles
{
    /// The noise module's field: Ken Perlin's improved 3D noise, scaled so each axis spreads as
    /// far as Unity's (0.58 root mean square, from 0.27 unscaled: UnityProbe particlesnow moved
    /// resting particles about 1 unit a second at strength 1). Unity's own field is not
    /// reproduced.
    internal static class SmoothNoise
    {
        internal const float Gain = 2.15f;

        public static float Sample(float x, float y, float z)
        {
            var p = Mathf.Permutation;
            float fx = Mathf.Floor(x), fy = Mathf.Floor(y), fz = Mathf.Floor(z);
            int xi = (int)fx & 255, yi = (int)fy & 255, zi = (int)fz & 255;
            x -= fx;
            y -= fy;
            z -= fz;
            float u = Fade(x), v = Fade(y), w = Fade(z);
            int a = p[xi] + yi, aa = p[a] + zi, ab = p[a + 1] + zi;
            int b = p[xi + 1] + yi, ba = p[b] + zi, bb = p[b + 1] + zi;
            float n = Lerp(w,
                Lerp(v, Lerp(u, Grad(p[aa], x, y, z), Grad(p[ba], x - 1f, y, z)),
                    Lerp(u, Grad(p[ab], x, y - 1f, z), Grad(p[bb], x - 1f, y - 1f, z))),
                Lerp(v, Lerp(u, Grad(p[aa + 1], x, y, z - 1f), Grad(p[ba + 1], x - 1f, y, z - 1f)),
                    Lerp(u, Grad(p[ab + 1], x, y - 1f, z - 1f), Grad(p[bb + 1], x - 1f, y - 1f, z - 1f))));
            return n * Gain;
        }

        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        static float Lerp(float t, float a, float b) => a + t * (b - a);

        static float Grad(int hash, float x, float y, float z)
        {
            int h = hash & 15;
            float a = h < 8 ? x : y;
            float b = h < 4 ? y : h == 12 || h == 14 ? x : z;
            return ((h & 1) == 0 ? a : -a) + ((h & 2) == 0 ? b : -b);
        }
    }
}
