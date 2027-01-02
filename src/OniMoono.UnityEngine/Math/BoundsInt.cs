using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace UnityEngine
{
    public struct BoundsInt : IEquatable<BoundsInt>, IFormattable
    {
        private Vector3Int m_Position;
        private Vector3Int m_Size;

        public BoundsInt(int xMin, int yMin, int zMin, int sizeX, int sizeY, int sizeZ) : this(new Vector3Int(xMin, yMin, zMin), new Vector3Int(sizeX, sizeY, sizeZ)) { }
        public BoundsInt(Vector3Int position, Vector3Int size) { m_Position = position; m_Size = size; }

        public int x { get => m_Position.x; set => m_Position.x = value; }
        public int y { get => m_Position.y; set => m_Position.y = value; }
        public int z { get => m_Position.z; set => m_Position.z = value; }
        public Vector3Int position { get => m_Position; set => m_Position = value; }
        public Vector3Int size { get => m_Size; set => m_Size = value; }
        public Vector3 center => new Vector3(x + m_Size.x / 2f, y + m_Size.y / 2f, z + m_Size.z / 2f);

        // A size may be negative: min is the lower end all the same. Setting a min keeps the max.
        public int xMin { get => Math.Min(x, x + m_Size.x); set { int max = xMax; m_Position.x = value; m_Size.x = max - value; } }
        public int yMin { get => Math.Min(y, y + m_Size.y); set { int max = yMax; m_Position.y = value; m_Size.y = max - value; } }
        public int zMin { get => Math.Min(z, z + m_Size.z); set { int max = zMax; m_Position.z = value; m_Size.z = max - value; } }
        public int xMax { get => Math.Max(x, x + m_Size.x); set => m_Size.x = value - x; }
        public int yMax { get => Math.Max(y, y + m_Size.y); set => m_Size.y = value - y; }
        public int zMax { get => Math.Max(z, z + m_Size.z); set => m_Size.z = value - z; }

        public Vector3Int min { get => new Vector3Int(xMin, yMin, zMin); set { xMin = value.x; yMin = value.y; zMin = value.z; } }
        public Vector3Int max { get => new Vector3Int(xMax, yMax, zMax); set { xMax = value.x; yMax = value.y; zMax = value.z; } }

        public void SetMinMax(Vector3Int minPosition, Vector3Int maxPosition) { min = minPosition; max = maxPosition; }

        public void ClampToBounds(BoundsInt bounds)
        {
            position = new Vector3Int(Inside(x, bounds.xMin, bounds.xMax), Inside(y, bounds.yMin, bounds.yMax), Inside(z, bounds.zMin, bounds.zMax));
            size = new Vector3Int(Math.Min(bounds.xMax - x, m_Size.x), Math.Min(bounds.yMax - y, m_Size.y), Math.Min(bounds.zMax - z, m_Size.z));

            static int Inside(int value, int min, int max) => Math.Max(Math.Min(max, value), min);
        }

        public bool Contains(Vector3Int position)
            => position.x >= xMin && position.y >= yMin && position.z >= zMin && position.x < xMax && position.y < yMax && position.z < zMax;

        public static bool operator ==(BoundsInt lhs, BoundsInt rhs) => lhs.m_Position == rhs.m_Position && lhs.m_Size == rhs.m_Size;
        public static bool operator !=(BoundsInt lhs, BoundsInt rhs) => !(lhs == rhs);
        public override bool Equals(object other) => other is BoundsInt b && Equals(b);
        public bool Equals(BoundsInt other) => this == other;
        public override int GetHashCode() => m_Position.GetHashCode() ^ (m_Size.GetHashCode() << 2);

        public override string ToString() => ToString(null, null);
        public string ToString(string format) => ToString(format, null);

        public string ToString(string format, IFormatProvider formatProvider)
        {
            formatProvider ??= CultureInfo.InvariantCulture.NumberFormat;
            return string.Format("Position: {0}, Size: {1}", m_Position.ToString(format, formatProvider), m_Size.ToString(format, formatProvider));
        }

        /// Every cell, along x first, then y, then z.
        public PositionEnumerator allPositionsWithin => new PositionEnumerator(min, max);

        public struct PositionEnumerator : IEnumerator<Vector3Int>
        {
            readonly Vector3Int _min, _max;
            Vector3Int _current;

            public PositionEnumerator(Vector3Int min, Vector3Int max)
            {
                _current = _min = min;
                _max = max;
                Reset();
            }

            public PositionEnumerator GetEnumerator() => this;

            public bool MoveNext()
            {
                if (_min.x >= _max.x || _min.y >= _max.y || _current.z >= _max.z) return false;
                _current.x++;
                if (_current.x < _max.x) return true;
                _current.x = _min.x;
                _current.y++;
                if (_current.y < _max.y) return true;
                _current.y = _min.y;
                _current.z++;
                return _current.z < _max.z;
            }

            public void Reset() => _current = new Vector3Int(_min.x - 1, _min.y, _min.z);
            public Vector3Int Current => _current;
            object IEnumerator.Current => _current;
            void IDisposable.Dispose() { }
        }
    }
}
