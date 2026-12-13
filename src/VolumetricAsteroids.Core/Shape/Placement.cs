namespace VolumetricAsteroids.Core
{
    /// <summary>An operation's own scale, rotation and offset.</summary>
    public sealed class Placement
    {
        private readonly Double3 _rx, _ry, _rz; // rows of the inverse rotation
        public double Scale { get; }
        public Double3 Offset { get; }
        /// <summary>Nothing is moved, turned or scaled.</summary>
        public bool IsIdentity { get; }

        public Placement(OperationArgs args)
        {
            Scale = args.Number("scale", 1);
            if (!(Scale > 0)) throw args.Error("scale must be greater than 0");
            Offset = args.Lengths("offset", new Double3(0, 0, 0));
            Double3 e = args.Vector("rotation", new Double3(0, 0, 0));
            double sx = DeterministicMath.Sin(e.X), cx = DeterministicMath.Cos(e.X), sy = DeterministicMath.Sin(e.Y),
                cy = DeterministicMath.Cos(e.Y), sz = DeterministicMath.Sin(e.Z), cz = DeterministicMath.Cos(e.Z);
            // columns of Rz*Ry*Rx are the rows of its inverse
            _rx = new Double3(cz * cy, sz * cy, -sy);
            _ry = new Double3(cz * sy * sx - sz * cx, sz * sy * sx + cz * cx, cy * sx);
            _rz = new Double3(cz * sy * cx + sz * sx, sz * sy * cx - cz * sx, cy * cx);
            IsIdentity = Scale == 1 && Offset.LengthSquared == 0 && e.LengthSquared == 0;
        }

        /// <summary>Rows of the inverse rotation, as <see cref="ToLocal"/> applies them.</summary>
        public Double3 RowX => _rx;
        public Double3 RowY => _ry;
        public Double3 RowZ => _rz;

        public Double3 ToLocal(Double3 p)
        {
            p = (p - Offset) * (1 / Scale);
            return new Double3(Double3.Dot(p, _rx), Double3.Dot(p, _ry), Double3.Dot(p, _rz));
        }

        public Double3 Rotate(Double3 p) => _rx * p.X + _ry * p.Y + _rz * p.Z;
    }
}
