using System.IO;

namespace VolumetricAsteroids.Core
{
    /// <summary>A bit's chance of being 0, learnt quickly and slowly at once.</summary>
    internal struct Bit
    {
        public ushort Fast, Slow;
        public static Bit[] Array(int n)
        {
            var a = new Bit[n];
            for (int i = 0; i < n; i++) a[i].Fast = a[i].Slow = 32768;
            return a;
        }

        public uint P { get { uint p = (uint)(Fast + Slow) >> 2; return p < 24 ? 24 : p > 32744 ? 32744 : p; } }

        public void Learn(int bit)
        {
            if (bit == 0) { Fast += (ushort)((65535 - Fast) >> 4); Slow += (ushort)((65535 - Slow) >> 7); }
            else { Fast -= (ushort)(Fast >> 4); Slow -= (ushort)(Slow >> 7); }
        }
    }

    /// <summary>Codes bits both ways, so that packing and unpacking share one description of the data.</summary>
    internal sealed class RangeCoder
    {
        private const uint Top = 1u << 24;
        private readonly MemoryStream _out;
        private ulong _low;
        private uint _range = 0xFFFFFFFF, _code;
        private byte _cache;
        private long _held = 1;
        private readonly byte[] _in;
        private int _at;

        public RangeCoder() { _out = new MemoryStream(); }

        public RangeCoder(byte[] data, int at)
        {
            _in = data; _at = at;
            for (int i = 0; i < 5; i++) _code = _code << 8 | Next();
        }

        public bool Decoding => _in != null;
        public bool AtEnd => _at == _in.Length;

        private byte Next()
        {
            if (_at >= _in.Length) throw new SaveException("damaged: cut off");
            return _in[_at++];
        }

        public int Code(int bit, ref Bit b)
        {
            uint bound = (_range >> 15) * b.P;
            if (_in == null)
            {
                if (bit == 0) _range = bound; else { _low += bound; _range -= bound; }
                while (_range < Top) { _range <<= 8; Shift(); }
            }
            else
            {
                if (_code < bound) { bit = 0; _range = bound; } else { bit = 1; _code -= bound; _range -= bound; }
                while (_range < Top) { _range <<= 8; _code = _code << 8 | Next(); }
            }
            b.Learn(bit);
            return bit;
        }

        private void Shift()
        {
            if (_low < 0xFF000000u || _low > 0xFFFFFFFFu)
            {
                byte carry = (byte)(_low >> 32), c = _cache;
                do { _out.WriteByte((byte)(c + carry)); c = 0xFF; } while (--_held != 0);
                _cache = (byte)(_low >> 24);
            }
            _held++;
            _low = (_low & 0x00FFFFFF) << 8;
        }

        public byte[] Finish()
        {
            for (int i = 0; i < 5; i++) Shift();
            return _out.ToArray();
        }

        /// <summary>A whole number of either sign; b has 66 entries.</summary>
        public int Number(int v, Bit[] b)
        {
            uint u = unchecked((uint)((v << 1) ^ (v >> 31)));
            int n = 0;
            if (!Decoding) while (n < 32 && u >> n != 0) n++;
            int bits = 0;
            while (bits < 32 && Code(bits < n ? 1 : 0, ref b[bits]) == 1) bits++;
            uint r = bits == 0 ? 0 : 1u;
            for (int i = bits - 2; i >= 0; i--) r = r << 1 | (uint)Code((int)(u >> i & 1), ref b[33 + i]);
            return unchecked((int)(r >> 1) ^ -(int)(r & 1));
        }
    }
}
