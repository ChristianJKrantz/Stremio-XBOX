using System;

namespace StremioXbox.Core
{
    internal static class MatroskaTiming
    {
        // Some HEVC tracks report half their encoded rate on Xbox. Only correct
        // that specific mismatch when the first video track corroborates it.
        public static double Resolve(double reported, byte[] data, int length)
        {
            if (reported <= 0 || data == null) return reported;
            var end = Math.Min(65536, Math.Min(length, data.Length));
            var pos = 0;
            if (!Find(data, ref pos, end, 0x1A45DFA3, out var header)) return reported;
            pos = header;
            if (!Find(data, ref pos, end, 0x18538067, out var segment) ||
                !Find(data, ref pos, segment, 0x1654AE6B, out var tracks)) return reported;

            while (Find(data, ref pos, tracks, 0xAE, out var entry))
            {
                if (Number(data, pos, entry, 0x83) == 1)
                {
                    var duration = Number(data, pos, entry, 0x23E383);
                    if (duration == 0) return reported;
                    var rate = 1e9 / duration;
                    return rate >= 20 && rate <= 120 && Math.Abs(rate - reported * 2) < 0.005 ? rate : reported;
                }

                pos = entry;
            }

            return reported;
        }

        private static ulong Number(byte[] data, int pos, int end, int id)
        {
            if (!Find(data, ref pos, end, id, out var next) || next - pos > 8) return 0;
            ulong value = 0;
            while (pos < next) value = (value << 8) | data[pos++];
            return value;
        }

        // Walk siblings only. Segment and Tracks may extend past the cached prefix.
        private static bool Find(byte[] data, ref int pos, int end, int wanted, out int next)
        {
            next = end;
            while (pos < end)
            {
                var id = ReadVint(data, ref pos, end, true);
                if (id < 0) return false;
                var size = ReadVint(data, ref pos, end, false);
                if (size < 0) return false;
                if (id == wanted)
                {
                    if (size > end - pos && id != 0x18538067 && id != 0x1654AE6B) return false;
                    next = pos + (int)Math.Min(size, end - pos);
                    return true;
                }

                if (size > end - pos) return false;
                pos += (int)size;
            }

            return false;
        }

        private static long ReadVint(byte[] data, ref int pos, int end, bool id)
        {
            if (pos >= end || data[pos] == 0) return -1;
            int first = data[pos++], mask = 128, extra = 0;
            while ((first & mask) == 0)
            {
                mask >>= 1;
                extra++;
            }

            if ((id && extra > 3) || extra > end - pos) return -1;
            long value = id ? first : first & (mask - 1);
            while (extra-- > 0) value = (value << 8) | data[pos++];
            return value;
        }
    }
}
