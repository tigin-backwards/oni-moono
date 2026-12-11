using System;

namespace OniMoono.GameTweaks
{
    internal static class AsyncCameraCells
    {
        const int TilePadding = 2;

        // The overlay upload uses inclusive cell indices. Leave a cell for filtering at
        // an interior edge. At the edge of the cluster ONI clamps the texture sample.
        internal static float CoveredScale(float x, float y, float size, float aspect, float requested,
            int width, int height, (int Left, int Bottom, int Right, int Top) cells)
        {
            if (size <= 0 || aspect <= 0 || width <= 0 || height <= 0 ||
                cells.Left > cells.Right || cells.Bottom > cells.Top || cells.Left >= width ||
                cells.Bottom >= height || cells.Right < 0 || cells.Top < 0) return 0;
            float scale = requested, halfWidth = size * aspect;
            if (cells.Left > 0) scale = Math.Min(scale, (x - cells.Left - 1) / halfWidth);
            if (cells.Right < width - 1) scale = Math.Min(scale, (cells.Right - x - 1) / halfWidth);
            if (cells.Bottom > 0) scale = Math.Min(scale, (y - cells.Bottom - 1) / size);
            if (cells.Top < height - 1) scale = Math.Min(scale, (cells.Top - y - 1) / size);
            return Math.Max(0, scale);
        }

        // GridArea is half-open. Keep the two-cell culling margin ONI's tiles need
        // without preparing other planetoids, including when a free camera is outside.
        internal static (int Left, int Bottom, int Right, int Top) ClipGuard(float x, float y, float size,
            float aspect, int left, int bottom, int width, int height, float scale)
        {
            float dx = size * scale * aspect + TilePadding, dy = size * scale + TilePadding;
            int Clamp(int value, int lo, int extent) => Math.Min(Math.Max(value, lo), lo + extent);
            return (Clamp((int)Math.Floor(x - dx), left, width), Clamp((int)Math.Floor(y - dy), bottom, height),
                Clamp((int)Math.Ceiling(x + dx), left, width), Clamp((int)Math.Ceiling(y + dy), bottom, height));
        }

        // Object overlays use inclusive visible cells. The far edge can round up
        // to the next cell. Keep a clipped world edge: the camera can reach it
        // during the frame without needing a larger geometry submission.
        internal static (int Left, int Bottom, int Right, int Top) HighlightCells(
            (int Left, int Bottom, int Right, int Top) geometry, int worldX, int worldY, int width, int height) =>
            (geometry.Left == worldX ? worldX : geometry.Left + TilePadding,
             geometry.Bottom == worldY ? worldY : geometry.Bottom + TilePadding,
             geometry.Right == worldX + width ? geometry.Right - 1 : geometry.Right - TilePadding,
             geometry.Top == worldY + height ? geometry.Top - 1 : geometry.Top - TilePadding);
    }
}
