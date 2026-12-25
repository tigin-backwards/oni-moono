namespace OniMoono.Desktop
{
    /// A window's or a monitor's position or size, in GLFW's points or in pixels.
    internal readonly record struct Int2(int X, int Y)
    {
        public static Int2 operator +(Int2 a, Int2 b) => new(a.X + b.X, a.Y + b.Y);
        public static Int2 operator -(Int2 a, Int2 b) => new(a.X - b.X, a.Y - b.Y);
        /// Each rounded toward zero.
        public static Int2 operator /(Int2 a, int b) => new(a.X / b, a.Y / b);
    }

    /// A pointer's position in a window, in GLFW's points.
    internal readonly record struct Double2(double X, double Y);
}
