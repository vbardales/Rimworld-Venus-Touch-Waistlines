using System;
using System.IO;
using System.Text;

namespace TailorMadeWaistlines
{
    /// <summary>
    /// Pure-byte decoder, encoder and backward warper for the MIT-safe <c>VTW_REMAP_V1</c>
    /// geometric UV displacement fields described in <c>Docs/ON-THE-FLY-REMAP-PIPELINE.md</c>.
    /// No Unity or RimWorld types are referenced so every invariant can be unit-tested offline.
    /// </summary>
    public static class GarmentRemap
    {
        public const int Channels = 4;
        public const ushort FormatVersion = 1;
        public const int MinGridSize = 2;
        public const int MaxGridSize = 512;
        public const float UvQuantScale = 16384.0f;

        public const byte FlagInsideBody = 1;
        public const byte FlagEaseBand = 2;
        public const byte FlagValid = 4;

        public const byte FacingNorth = 0;
        public const byte FacingEast = 1;
        public const byte FacingSouth = 2;

        private static readonly byte[] MagicBytes = { (byte)'V', (byte)'T', (byte)'W', (byte)'R' };

        public sealed class RemapField
        {
            public int GridSize { get; }
            public string ProfileKey { get; }
            public byte Facing { get; }
            public short[] DuQ { get; }
            public short[] DvQ { get; }
            public byte[] Flags { get; }

            public RemapField(int gridSize, string profileKey, byte facing, short[] duQ, short[] dvQ, byte[] flags)
            {
                if (gridSize < MinGridSize || gridSize > MaxGridSize)
                    throw new ArgumentOutOfRangeException(nameof(gridSize));
                if (string.IsNullOrEmpty(profileKey))
                    throw new ArgumentException("profileKey must be non-empty.", nameof(profileKey));
                if (facing > FacingSouth)
                    throw new ArgumentOutOfRangeException(nameof(facing));
                int count = gridSize * gridSize;
                if (duQ == null || duQ.Length != count) throw new ArgumentException("duQ length mismatch.", nameof(duQ));
                if (dvQ == null || dvQ.Length != count) throw new ArgumentException("dvQ length mismatch.", nameof(dvQ));
                if (flags == null || flags.Length != count) throw new ArgumentException("flags length mismatch.", nameof(flags));

                GridSize = gridSize;
                ProfileKey = profileKey;
                Facing = facing;
                DuQ = duQ;
                DvQ = dvQ;
                Flags = flags;
            }
        }

        public static byte[] Encode(RemapField field)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            byte[] keyBytes = Encoding.UTF8.GetBytes(field.ProfileKey);
            if (keyBytes.Length == 0 || keyBytes.Length > 255)
                throw new ArgumentException("profileKey UTF-8 length must be 1..255 bytes.");

            int count = field.GridSize * field.GridSize;
            int totalBytes = 4 + 2 + 2 + 1 + keyBytes.Length + 1 + count * 5;
            var buffer = new byte[totalBytes];
            int pos = 0;

            Buffer.BlockCopy(MagicBytes, 0, buffer, pos, 4); pos += 4;
            WriteUInt16LE(buffer, ref pos, FormatVersion);
            WriteUInt16LE(buffer, ref pos, (ushort)field.GridSize);
            buffer[pos++] = (byte)keyBytes.Length;
            Buffer.BlockCopy(keyBytes, 0, buffer, pos, keyBytes.Length); pos += keyBytes.Length;
            buffer[pos++] = field.Facing;

            for (int i = 0; i < count; i++)
            {
                WriteInt16LE(buffer, ref pos, field.DuQ[i]);
                WriteInt16LE(buffer, ref pos, field.DvQ[i]);
                buffer[pos++] = field.Flags[i];
            }
            return buffer;
        }

        public static bool TryDecode(byte[] data, out RemapField field, out string error)
        {
            field = null;
            error = null;
            if (data == null || data.Length < 10)
            {
                error = "data is null or shorter than header.";
                return false;
            }
            if (data[0] != MagicBytes[0] || data[1] != MagicBytes[1] || data[2] != MagicBytes[2] || data[3] != MagicBytes[3])
            {
                error = "invalid magic header (expected VTWR).";
                return false;
            }
            int pos = 4;
            ushort version = ReadUInt16LE(data, ref pos);
            if (version != FormatVersion)
            {
                error = "unsupported format version: " + version;
                return false;
            }
            ushort gridSize = ReadUInt16LE(data, ref pos);
            if (gridSize < MinGridSize || gridSize > MaxGridSize)
            {
                error = "gridSize out of range: " + gridSize;
                return false;
            }
            int keyLen = data[pos++];
            if (keyLen == 0 || pos + keyLen + 1 > data.Length)
            {
                error = "invalid or truncated profileKey.";
                return false;
            }
            string profileKey = Encoding.UTF8.GetString(data, pos, keyLen);
            pos += keyLen;
            byte facing = data[pos++];
            if (facing > FacingSouth)
            {
                error = "invalid facing byte: " + facing;
                return false;
            }

            int count = gridSize * gridSize;
            long expectedBytes = (long)pos + (long)count * 5L;
            if (data.Length != expectedBytes)
            {
                error = "payload size mismatch (expected " + expectedBytes + ", got " + data.Length + ").";
                return false;
            }

            var duQ = new short[count];
            var dvQ = new short[count];
            var flags = new byte[count];
            for (int i = 0; i < count; i++)
            {
                duQ[i] = ReadInt16LE(data, ref pos);
                dvQ[i] = ReadInt16LE(data, ref pos);
                flags[i] = data[pos++];
            }

            field = new RemapField(gridSize, profileKey, facing, duQ, dvQ, flags);
            return true;
        }

        public static bool FacingFromName(string facingName, out byte facing)
        {
            if (string.Equals(facingName, "north", StringComparison.OrdinalIgnoreCase)) { facing = FacingNorth; return true; }
            if (string.Equals(facingName, "east", StringComparison.OrdinalIgnoreCase)) { facing = FacingEast; return true; }
            if (string.Equals(facingName, "south", StringComparison.OrdinalIgnoreCase)) { facing = FacingSouth; return true; }
            facing = 0;
            return false;
        }

        public static bool TryLoadFromFile(string path, out RemapField field)
        {
            field = null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                return TryDecode(bytes, out field, out _);
            }
            catch
            {
                field = null;
                return false;
            }
        }

        /// <summary>
        /// Loads a <c>.vtwr</c> file only if its header <see cref="RemapField.ProfileKey"/> and
        /// <see cref="RemapField.Facing"/> match the caller's expectation, preventing misplaced files
        /// from silently warping a garment with the wrong body/facing field.
        /// </summary>
        public static bool TryLoadForProfile(string path, string expectedProfileKey, byte expectedFacing, out RemapField field)
        {
            field = null;
            if (string.IsNullOrEmpty(expectedProfileKey) || expectedFacing > FacingSouth) return false;
            if (!TryLoadFromFile(path, out RemapField candidate)) return false;
            if (!string.Equals(candidate.ProfileKey, expectedProfileKey, StringComparison.Ordinal)
                || candidate.Facing != expectedFacing)
                return false;
            field = candidate;
            return true;
        }

        /// <summary>
        /// Backward-warps an RGBA garment texture (top row first) through a <see cref="RemapField"/>.
        /// Never mutates <paramref name="sourceRgba"/>. Uses alpha-premultiplied bilinear sampling so
        /// transparent edges never bleed dark halos and open-front garments keep their transparent cutouts.
        /// </summary>
        public static byte[] Warp(byte[] sourceRgba, int width, int height, RemapField field)
        {
            if (sourceRgba == null) throw new ArgumentNullException(nameof(sourceRgba));
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (width <= 0 || height <= 0 || sourceRgba.Length != width * height * Channels)
                throw new ArgumentException("sourceRgba must hold width * height * 4 bytes.");

            var dst = new byte[sourceRgba.Length];
            int g = field.GridSize;
            float gMax = g - 1;
            short[] duQ = field.DuQ;
            short[] dvQ = field.DvQ;
            byte[] flags = field.Flags;

            for (int y = 0; y < height; y++)
            {
                float v = (y + 0.5f) / height;
                float gy = v * gMax;
                int gy0 = (int)gy;
                if (gy0 < 0) gy0 = 0;
                if (gy0 > g - 2) gy0 = g - 2;
                int gy1 = gy0 + 1;
                float fy = gy - gy0;

                int row0 = gy0 * g;
                int row1 = gy1 * g;

                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    float gx = u * gMax;
                    int gx0 = (int)gx;
                    if (gx0 < 0) gx0 = 0;
                    if (gx0 > g - 2) gx0 = g - 2;
                    int gx1 = gx0 + 1;
                    float fx = gx - gx0;

                    int i00 = row0 + gx0;
                    int i10 = row0 + gx1;
                    int i01 = row1 + gx0;
                    int i11 = row1 + gx1;

                    float w00 = (1f - fx) * (1f - fy);
                    float w10 = fx * (1f - fy);
                    float w01 = (1f - fx) * fy;
                    float w11 = fx * fy;

                    float validWeight = 0f;
                    float duSum = 0f;
                    float dvSum = 0f;

                    if ((flags[i00] & FlagValid) != 0) { validWeight += w00; duSum += w00 * duQ[i00]; dvSum += w00 * dvQ[i00]; }
                    if ((flags[i10] & FlagValid) != 0) { validWeight += w10; duSum += w10 * duQ[i10]; dvSum += w10 * dvQ[i10]; }
                    if ((flags[i01] & FlagValid) != 0) { validWeight += w01; duSum += w01 * duQ[i01]; dvSum += w01 * dvQ[i01]; }
                    if ((flags[i11] & FlagValid) != 0) { validWeight += w11; duSum += w11 * duQ[i11]; dvSum += w11 * dvQ[i11]; }

                    if (validWeight < 0.5f) continue;

                    float du = (duSum / validWeight) / UvQuantScale;
                    float dv = (dvSum / validWeight) / UvQuantScale;

                    float su = u + du;
                    float sv = v + dv;
                    if (su < 0f || su > 1f || sv < 0f || sv > 1f) continue;

                    SamplePremultipliedBilinear(sourceRgba, width, height, su, sv, dst, (y * width + x) * Channels);
                }
            }
            return dst;
        }

        private static void SamplePremultipliedBilinear(byte[] src, int w, int h, float u, float v, byte[] dst, int dstOffset)
        {
            float sx = u * w - 0.5f;
            float sy = v * h - 0.5f;
            int x0 = (int)Math.Floor(sx);
            int y0 = (int)Math.Floor(sy);
            float tx = sx - x0;
            float ty = sy - y0;

            float rSum = 0f, gSum = 0f, bSum = 0f, aSum = 0f;
            Accumulate(src, w, h, x0, y0, (1f - tx) * (1f - ty), ref rSum, ref gSum, ref bSum, ref aSum);
            Accumulate(src, w, h, x0 + 1, y0, tx * (1f - ty), ref rSum, ref gSum, ref bSum, ref aSum);
            Accumulate(src, w, h, x0, y0 + 1, (1f - tx) * ty, ref rSum, ref gSum, ref bSum, ref aSum);
            Accumulate(src, w, h, x0 + 1, y0 + 1, tx * ty, ref rSum, ref gSum, ref bSum, ref aSum);

            if (aSum <= 1e-4f) return;

            dst[dstOffset] = ClampByte(rSum / aSum);
            dst[dstOffset + 1] = ClampByte(gSum / aSum);
            dst[dstOffset + 2] = ClampByte(bSum / aSum);
            dst[dstOffset + 3] = ClampByte(aSum * 255f);
        }

        private static void Accumulate(byte[] src, int w, int h, int x, int y, float weight, ref float rSum, ref float gSum, ref float bSum, ref float aSum)
        {
            if (weight <= 0f || x < 0 || x >= w || y < 0 || y >= h) return;
            int idx = (y * w + x) * Channels;
            float a = src[idx + 3] / 255f;
            if (a <= 0f) return;
            float wa = weight * a;
            rSum += src[idx] * wa;
            gSum += src[idx + 1] * wa;
            bSum += src[idx + 2] * wa;
            aSum += wa;
        }

        private static byte ClampByte(float value)
        {
            int iv = (int)Math.Round(value);
            if (iv < 0) return 0;
            if (iv > 255) return 255;
            return (byte)iv;
        }

        private static void WriteUInt16LE(byte[] buf, ref int pos, ushort v)
        {
            buf[pos++] = (byte)(v & 0xFF);
            buf[pos++] = (byte)((v >> 8) & 0xFF);
        }

        private static void WriteInt16LE(byte[] buf, ref int pos, short v)
        {
            buf[pos++] = (byte)(v & 0xFF);
            buf[pos++] = (byte)((v >> 8) & 0xFF);
        }

        private static ushort ReadUInt16LE(byte[] buf, ref int pos)
        {
            ushort v = (ushort)(buf[pos] | (buf[pos + 1] << 8));
            pos += 2;
            return v;
        }

        private static short ReadInt16LE(byte[] buf, ref int pos)
        {
            short v = (short)(buf[pos] | (buf[pos + 1] << 8));
            pos += 2;
            return v;
        }
    }
}
