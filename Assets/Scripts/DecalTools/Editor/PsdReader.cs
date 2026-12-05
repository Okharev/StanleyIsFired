using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace DecalTools.Editor
{
    internal readonly struct PsdChannelInfo
    {
        public readonly short ChannelId;
        public readonly long ByteLength;

        public PsdChannelInfo(short channelId, long byteLength)
        {
            ChannelId = channelId;
            ByteLength = byteLength;
        }
    }

    internal sealed class PsdLayerInfo
    {
        public int Index;
        public string Name;
        public int Top;
        public int Left;
        public int Bottom;
        public int Right;
        public bool Visible;
        public byte Opacity;
        public byte Clipping;
        public string BlendMode;
        public uint SectionType; // 0 = normal layer, 1/2 = folder open/closed, 3 = folder end
        public List<PsdChannelInfo> Channels;
        public long DataOffset;

        public int Width => Math.Max(0, Right - Left);
        public int Height => Math.Max(0, Bottom - Top);
        public bool IsFolderMarker => SectionType == 1 || SectionType == 2 || SectionType == 3;
        public bool IsPixelLayer => !IsFolderMarker && Width > 0 && Height > 0;
    }

    internal sealed class PsdDocument
    {
        public string FilePath;
        public ushort Version;
        public int Width;
        public int Height;
        public ushort Depth;
        public ushort ColorMode;
        public List<PsdLayerInfo> Layers;
    }

    internal readonly struct PixelRect
    {
        public readonly int X0;
        public readonly int Y0;
        public readonly int X1;
        public readonly int Y1;

        public int Width => X1 - X0;
        public int Height => Y1 - Y0;
        public bool IsValid => X1 > X0 && Y1 > Y0;

        public PixelRect(int x0, int y0, int x1, int y1)
        {
            X0 = x0;
            Y0 = y0;
            X1 = x1;
            Y1 = y1;
        }
    }

    /// <summary>
    /// Minimal, zero-dependency 8-bit RGB/RGBA PSD &amp; PSB layer reader and straight-alpha compositor.
    /// Supports Raw (0), PackBits RLE (1), ZIP (2), and ZIP with horizontal prediction (3).
    /// </summary>
    internal static class PsdReader
    {
        private static readonly HashSet<string> BackgroundNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "background",
            "arrière-plan",
            "arriere-plan"
        };

        private static readonly HashSet<string> WindowsReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private static readonly HashSet<string> PsbLongTags = new HashSet<string>(StringComparer.Ordinal)
        {
            "LMsk", "Lr16", "Lr32", "Layr", "Mt16", "Mt32", "Mtrn",
            "Alph", "FMsk", "lnk2", "FEid", "FXid", "PxSD", "cinf",
            "artd", "pths", "extn", "cin2"
        };

        private static readonly Encoding Latin1Encoding = Encoding.GetEncoding(28591);
        private static readonly Regex IllegalCharsRegex = new Regex(@"[<>:""/\\|?*\x00-\x1f]", RegexOptions.Compiled);
        private static readonly Regex DashSeparatorRegex = new Regex(@"\s*-\s*", RegexOptions.Compiled);
        private static readonly Regex WhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled);
        private static readonly Regex MultiUnderscoreRegex = new Regex(@"_+", RegexOptions.Compiled);

        public static PsdDocument ReadMetadata(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("PSD file not found.", filePath);

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var br = new BinaryReader(fs, Latin1Encoding, leaveOpen: false))
            {
                if (fs.Length < 26)
                    throw new InvalidDataException($"File too small to be a PSD: {filePath}");

                string sig = ReadAscii(br, 4);
                ushort version = ReadUInt16BE(br);
                fs.Seek(6, SeekOrigin.Current); // reserved
                ReadUInt16BE(br); // channel count
                int height = checked((int)ReadUInt32BE(br));
                int width = checked((int)ReadUInt32BE(br));
                ushort depth = ReadUInt16BE(br);
                ushort colorMode = ReadUInt16BE(br);

                if (sig != "8BPS" || (version != 1 && version != 2))
                    throw new InvalidDataException($"Not a valid PSD/PSB file: {filePath}");

                if (colorMode != 3 || depth != 8)
                    throw new NotSupportedException(
                        $"Only 8-bit RGB PSD/PSB files are supported (got colorMode={colorMode}, depth={depth}).");

                bool isPsb = version == 2;
                var layers = new List<PsdLayerInfo>();

                // Color mode data section
                uint colorLen = ReadUInt32BE(br);
                fs.Seek(colorLen, SeekOrigin.Current);

                // Image resources section
                uint resourceLen = ReadUInt32BE(br);
                fs.Seek(resourceLen, SeekOrigin.Current);

                // Layer and mask information section
                long layerMaskLen = ReadLengthBE(br, isPsb);
                if (layerMaskLen > 0)
                {
                    long layerInfoLen = ReadLengthBE(br, isPsb);
                    if (layerInfoLen > 0)
                    {
                        short rawCount = ReadInt16BE(br);
                        int layerCount = Math.Abs((int)rawCount);

                        for (int i = 0; i < layerCount; i++)
                        {
                            int top = ReadInt32BE(br);
                            int left = ReadInt32BE(br);
                            int bottom = ReadInt32BE(br);
                            int right = ReadInt32BE(br);
                            ushort numChannels = ReadUInt16BE(br);

                            var channels = new List<PsdChannelInfo>(numChannels);
                            for (int c = 0; c < numChannels; c++)
                            {
                                short cid = ReadInt16BE(br);
                                long clen = ReadLengthBE(br, isPsb);
                                channels.Add(new PsdChannelInfo(cid, clen));
                            }

                            string blendSig = ReadAscii(br, 4);
                            if (blendSig != "8BIM")
                                throw new InvalidDataException($"Corrupt layer blend signature at layer {i}: '{blendSig}'.");

                            string blendMode = ReadAscii(br, 4);
                            byte opacity = br.ReadByte();
                            byte clipping = br.ReadByte();
                            byte flags = br.ReadByte();
                            br.ReadByte(); // filler
                            uint extraLen = ReadUInt32BE(br);
                            long extraEnd = fs.Position + extraLen;

                            // Layer mask data
                            uint maskLen = ReadUInt32BE(br);
                            fs.Seek(maskLen, SeekOrigin.Current);

                            // Layer blending ranges
                            uint blendRangesLen = ReadUInt32BE(br);
                            fs.Seek(blendRangesLen, SeekOrigin.Current);

                            // Pascal name padded to 4-byte boundary
                            byte nameLen = br.ReadByte();
                            byte[] nameBytes = br.ReadBytes(nameLen);
                            string layerName = Latin1Encoding.GetString(nameBytes);
                            int pad = (4 - ((1 + nameLen) % 4)) % 4;
                            if (pad > 0)
                                fs.Seek(pad, SeekOrigin.Current);

                            uint sectionType = 0;
                            while (fs.Position + 12 <= extraEnd)
                            {
                                string tagSig = ReadAscii(br, 4);
                                string tagKey = ReadAscii(br, 4);
                                if (tagSig != "8BIM" && tagSig != "8B64")
                                    break;

                                bool longTag = isPsb && PsbLongTags.Contains(tagKey);
                                long tagLen = ReadLengthBE(br, longTag);
                                long tagStart = fs.Position;

                                if (tagKey == "luni" && tagLen >= 4)
                                {
                                    uint charCount = ReadUInt32BE(br);
                                    byte[] uniBytes = br.ReadBytes(checked((int)(charCount * 2)));
                                    layerName = Encoding.BigEndianUnicode.GetString(uniBytes).TrimEnd('\0');
                                }
                                else if ((tagKey == "lsct" || tagKey == "lsdk") && tagLen >= 4)
                                {
                                    sectionType = ReadUInt32BE(br);
                                }

                                long paddedTagLen = tagLen + (tagLen & 1L);
                                fs.Seek(tagStart + paddedTagLen, SeekOrigin.Begin);
                            }

                            fs.Seek(extraEnd, SeekOrigin.Begin);

                            layers.Add(new PsdLayerInfo
                            {
                                Index = i,
                                Name = layerName,
                                Top = top,
                                Left = left,
                                Bottom = bottom,
                                Right = right,
                                Visible = (flags & 2) == 0,
                                Opacity = opacity,
                                Clipping = clipping,
                                BlendMode = blendMode,
                                SectionType = sectionType,
                                Channels = channels
                            });
                        }

                        long cursor = fs.Position;
                        for (int i = 0; i < layers.Count; i++)
                        {
                            layers[i].DataOffset = cursor;
                            var chs = layers[i].Channels;
                            for (int c = 0; c < chs.Count; c++)
                                cursor += chs[c].ByteLength;
                        }
                    }
                }

                return new PsdDocument
                {
                    FilePath = filePath,
                    Version = version,
                    Width = width,
                    Height = height,
                    Depth = depth,
                    ColorMode = colorMode,
                    Layers = layers
                };
            }
        }

        public static byte[] DecodeLayerRgbaTopDown(PsdDocument doc, PsdLayerInfo layer)
        {
            byte[] canvas = new byte[doc.Width * doc.Height * 4];
            if (!layer.IsPixelLayer)
                return canvas;

            int lw = layer.Width;
            int lh = layer.Height;
            int planeSize = checked(lw * lh);
            bool isPsb = doc.Version == 2;

            byte[] rPlane = null;
            byte[] gPlane = null;
            byte[] bPlane = null;
            byte[] aPlane = null;

            using (var fs = new FileStream(doc.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(layer.DataOffset, SeekOrigin.Begin);
                foreach (var ch in layer.Channels)
                {
                    if ((ch.ChannelId != 0 && ch.ChannelId != 1 && ch.ChannelId != 2 && ch.ChannelId != -1) ||
                        ch.ByteLength < 2)
                    {
                        fs.Seek(ch.ByteLength, SeekOrigin.Current);
                        continue;
                    }

                    byte[] raw = ReadExactBytes(fs, checked((int)ch.ByteLength));
                    ushort compression = (ushort)((raw[0] << 8) | raw[1]);
                    byte[] plane = DecodeChannelPlane(raw, compression, lw, lh, planeSize, isPsb, layer);

                    switch (ch.ChannelId)
                    {
                        case 0: rPlane = plane; break;
                        case 1: gPlane = plane; break;
                        case 2: bPlane = plane; break;
                        case -1: aPlane = plane; break;
                    }
                }
            }

            int dstX0 = Math.Max(0, layer.Left);
            int dstY0 = Math.Max(0, layer.Top);
            int dstX1 = Math.Min(doc.Width, layer.Right);
            int dstY1 = Math.Min(doc.Height, layer.Bottom);

            if (dstX1 <= dstX0 || dstY1 <= dstY0)
                return canvas;

            byte opacity = layer.Opacity;
            for (int y = dstY0; y < dstY1; y++)
            {
                int srcRow = (y - layer.Top) * lw;
                int dstRow = y * doc.Width;
                for (int x = dstX0; x < dstX1; x++)
                {
                    int srcIdx = srcRow + (x - layer.Left);
                    int dstIdx = (dstRow + x) * 4;
                    byte alpha = aPlane != null ? aPlane[srcIdx] : (byte)255;
                    if (opacity < 255)
                        alpha = (byte)((alpha * opacity + 127) / 255);

                    canvas[dstIdx] = rPlane != null ? rPlane[srcIdx] : (byte)0;
                    canvas[dstIdx + 1] = gPlane != null ? gPlane[srcIdx] : (byte)0;
                    canvas[dstIdx + 2] = bPlane != null ? bPlane[srcIdx] : (byte)0;
                    canvas[dstIdx + 3] = alpha;
                }
            }

            return canvas;
        }

        public static bool IsHiddenBackground(PsdDocument doc, PsdLayerInfo layer)
        {
            if (layer.Index != 0 || layer.Visible)
                return false;

            if (BackgroundNames.Contains(layer.Name.Trim()))
                return true;

            if (layer.Width == doc.Width && layer.Height == doc.Height)
            {
                byte[] rgba = DecodeLayerRgbaTopDown(doc, layer);
                for (int i = 3; i < rgba.Length; i += 4)
                {
                    if (rgba[i] < 255)
                        return false;
                }
                return true;
            }

            return false;
        }

        public static int FindDefaultBaseLayerIndex(PsdDocument doc)
        {
            int fallback = -1;
            foreach (var layer in doc.Layers)
            {
                if (!layer.IsPixelLayer)
                    continue;
                if (fallback < 0)
                    fallback = layer.Index;
                if (!IsHiddenBackground(doc, layer))
                    return layer.Index;
            }
            return fallback;
        }

        public static byte[] CompositeStraightAlpha(byte[] baseRgba, byte[] overlayRgba, bool clipToBase)
        {
            int len = baseRgba.Length;
            byte[] result = new byte[len];

            for (int i = 0; i < len; i += 4)
            {
                byte br = baseRgba[i];
                byte bg = baseRgba[i + 1];
                byte bb = baseRgba[i + 2];
                byte ba = baseRgba[i + 3];

                byte or = overlayRgba[i];
                byte og = overlayRgba[i + 1];
                byte ob = overlayRgba[i + 2];
                int oa = overlayRgba[i + 3];

                if (clipToBase)
                    oa = (oa * ba + 127) / 255;

                if (oa == 0)
                {
                    result[i] = br;
                    result[i + 1] = bg;
                    result[i + 2] = bb;
                    result[i + 3] = ba;
                }
                else if (oa == 255)
                {
                    result[i] = or;
                    result[i + 1] = og;
                    result[i + 2] = ob;
                    result[i + 3] = 255;
                }
                else
                {
                    float sa = oa * (1f / 255f);
                    float da = ba * (1f / 255f);
                    float invSa = 1f - sa;
                    float outA = sa + da * invSa;

                    if (outA <= 0f)
                    {
                        result[i] = 0;
                        result[i + 1] = 0;
                        result[i + 2] = 0;
                        result[i + 3] = 0;
                    }
                    else
                    {
                        float invOutA = 1f / outA;
                        float dWeight = da * invSa;
                        result[i] = ClampByte((or * sa + br * dWeight) * invOutA);
                        result[i + 1] = ClampByte((og * sa + bg * dWeight) * invOutA);
                        result[i + 2] = ClampByte((ob * sa + bb * dWeight) * invOutA);
                        result[i + 3] = ClampByte(outA * 255f);
                    }
                }
            }

            return result;
        }

        public static PixelRect ComputeSharedTrimBox(IList<byte[]> images, int width, int height, int padding)
        {
            int x0 = width;
            int y0 = height;
            int x1 = 0;
            int y1 = 0;

            for (int n = 0; n < images.Count; n++)
            {
                byte[] img = images[n];
                for (int y = 0; y < height; y++)
                {
                    int rowOffset = y * width * 4;
                    for (int x = 0; x < width; x++)
                    {
                        if (img[rowOffset + x * 4 + 3] > 0)
                        {
                            if (x < x0) x0 = x;
                            if (y < y0) y0 = y;
                            if (x + 1 > x1) x1 = x + 1;
                            if (y + 1 > y1) y1 = y + 1;
                        }
                    }
                }
            }

            if (x1 <= x0 || y1 <= y0)
                return new PixelRect(0, 0, width, height);

            return new PixelRect(
                Math.Max(0, x0 - padding),
                Math.Max(0, y0 - padding),
                Math.Min(width, x1 + padding),
                Math.Min(height, y1 + padding));
        }

        public static byte[] CropTopDownRgba(byte[] src, int srcWidth, PixelRect rect)
        {
            int dstW = rect.Width;
            int dstH = rect.Height;
            byte[] dst = new byte[dstW * dstH * 4];
            int rowBytes = dstW * 4;

            for (int y = 0; y < dstH; y++)
            {
                int srcOffset = ((rect.Y0 + y) * srcWidth + rect.X0) * 4;
                int dstOffset = y * rowBytes;
                Buffer.BlockCopy(src, srcOffset, dst, dstOffset, rowBytes);
            }

            return dst;
        }

        public static byte[] EncodeTopDownRgbaToPng(byte[] rgbaTopDown, int width, int height)
        {
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                int srcRow = y * width * 4;
                int dstRow = (height - 1 - y) * width; // Unity Texture2D is bottom-up
                for (int x = 0; x < width; x++)
                {
                    int s = srcRow + x * 4;
                    pixels[dstRow + x] = new Color32(
                        rgbaTopDown[s],
                        rgbaTopDown[s + 1],
                        rgbaTopDown[s + 2],
                        rgbaTopDown[s + 3]);
                }
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                return tex.EncodeToPNG();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        public static string SanitizeFileName(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name))
                return fallback;

            string cleaned = IllegalCharsRegex.Replace(name, string.Empty);
            cleaned = DashSeparatorRegex.Replace(cleaned, "_");
            cleaned = WhitespaceRegex.Replace(cleaned, "_");
            cleaned = cleaned.Trim('.', ' ', '_');
            cleaned = MultiUnderscoreRegex.Replace(cleaned, "_");

            if (string.IsNullOrEmpty(cleaned) || WindowsReservedNames.Contains(cleaned))
                return fallback;

            return cleaned;
        }

        private static byte[] DecodeChannelPlane(
            byte[] raw,
            ushort compression,
            int width,
            int height,
            int planeSize,
            bool isPsb,
            PsdLayerInfo layer)
        {
            switch (compression)
            {
                case 0: // Raw
                {
                    byte[] plane = new byte[planeSize];
                    int count = Math.Min(planeSize, Math.Max(0, raw.Length - 2));
                    Buffer.BlockCopy(raw, 2, plane, 0, count);
                    return plane;
                }
                case 1: // PackBits RLE
                {
                    int rowLenSize = isPsb ? 4 : 2;
                    int pos = 2 + height * rowLenSize;
                    byte[] plane = new byte[planeSize];

                    for (int y = 0; y < height; y++)
                    {
                        int rOff = 2 + y * rowLenSize;
                        int rowLen = isPsb
                            ? (raw[rOff] << 24) | (raw[rOff + 1] << 16) | (raw[rOff + 2] << 8) | raw[rOff + 3]
                            : (raw[rOff] << 8) | raw[rOff + 1];

                        DecodePackBitsRow(raw, pos, rowLen, plane, y * width, width);
                        pos += rowLen;
                    }

                    return plane;
                }
                case 2: // ZIP without prediction
                    return DecompressZlib(raw, 2, raw.Length - 2, planeSize);

                case 3: // ZIP with horizontal byte-difference prediction
                {
                    byte[] plane = DecompressZlib(raw, 2, raw.Length - 2, planeSize);
                    for (int y = 0; y < height; y++)
                    {
                        int rowStart = y * width;
                        byte acc = 0;
                        for (int x = 0; x < width; x++)
                        {
                            acc = unchecked((byte)(acc + plane[rowStart + x]));
                            plane[rowStart + x] = acc;
                        }
                    }
                    return plane;
                }
                default:
                    throw new NotSupportedException(
                        $"Unsupported PSD channel compression mode {compression} in layer [{layer.Index}] '{layer.Name}'.");
            }
        }

        private static void DecodePackBitsRow(byte[] src, int srcOffset, int srcLen, byte[] dst, int dstOffset, int width)
        {
            int srcEnd = Math.Min(src.Length, srcOffset + srcLen);
            int dstEnd = dstOffset + width;
            int s = srcOffset;
            int d = dstOffset;

            while (s < srcEnd && d < dstEnd)
            {
                byte header = src[s++];
                if (header < 128)
                {
                    int count = Math.Min(header + 1, Math.Min(srcEnd - s, dstEnd - d));
                    Buffer.BlockCopy(src, s, dst, d, count);
                    s += header + 1;
                    d += count;
                }
                else if (header > 128)
                {
                    if (s >= srcEnd)
                        break;
                    byte val = src[s++];
                    int count = Math.Min(257 - header, dstEnd - d);
                    for (int k = 0; k < count; k++)
                        dst[d++] = val;
                }
                // header == 128 is a no-op
            }
        }

        private static byte[] DecompressZlib(byte[] src, int offset, int length, int expectedSize)
        {
            if (length < 2)
                return new byte[expectedSize];

            // Skip RFC 1950 2-byte zlib header (plus 4-byte FDICT if flag bit 5 is set)
            byte flg = src[offset + 1];
            int headerBytes = (flg & 0x20) != 0 ? 6 : 2;
            int payloadOffset = offset + headerBytes;
            int payloadLen = Math.Max(0, length - headerBytes);

            byte[] output = new byte[expectedSize];
            using (var ms = new MemoryStream(src, payloadOffset, payloadLen, writable: false))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            {
                int total = 0;
                while (total < expectedSize)
                {
                    int read = ds.Read(output, total, expectedSize - total);
                    if (read <= 0)
                        break;
                    total += read;
                }
            }
            return output;
        }

        private static byte ClampByte(float value)
        {
            int rounded = (int)(value + 0.5f);
            if (rounded < 0) return 0;
            if (rounded > 255) return 255;
            return (byte)rounded;
        }

        private static byte[] ReadExactBytes(Stream stream, int count)
        {
            byte[] buf = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buf, offset, count - offset);
                if (read <= 0)
                    throw new EndOfStreamException("Unexpected end of PSD channel payload.");
                offset += read;
            }
            return buf;
        }

        private static string ReadAscii(BinaryReader br, int count)
        {
            return Encoding.ASCII.GetString(br.ReadBytes(count));
        }

        private static ushort ReadUInt16BE(BinaryReader br)
        {
            byte[] b = br.ReadBytes(2);
            return (ushort)((b[0] << 8) | b[1]);
        }

        private static short ReadInt16BE(BinaryReader br)
        {
            return unchecked((short)ReadUInt16BE(br));
        }

        private static uint ReadUInt32BE(BinaryReader br)
        {
            byte[] b = br.ReadBytes(4);
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        private static int ReadInt32BE(BinaryReader br)
        {
            return unchecked((int)ReadUInt32BE(br));
        }

        private static long ReadLengthBE(BinaryReader br, bool isPsb)
        {
            if (!isPsb)
                return ReadUInt32BE(br);

            byte[] b = br.ReadBytes(8);
            ulong val =
                ((ulong)b[0] << 56) | ((ulong)b[1] << 48) | ((ulong)b[2] << 40) | ((ulong)b[3] << 32) |
                ((ulong)b[4] << 24) | ((ulong)b[5] << 16) | ((ulong)b[6] << 8) | b[7];
            return checked((long)val);
        }
    }
}
