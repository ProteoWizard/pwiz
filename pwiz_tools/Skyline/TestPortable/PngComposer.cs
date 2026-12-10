/*
 * Original author: Nicholas Shulman <nicksh .at. u.washington.edu>,
 *                  MacCoss Lab, Department of Genome Sciences, UW
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2026 University of Washington - Seattle, WA
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace pwiz.SkylineTestPortable
{
    /// <summary>
    /// Places PNG images side by side in one PNG, for a tutorial screenshot of several windows that WinForms Skyline
    /// shows next to each other. It reads the 8-bit, non-interlaced RGB and RGBA images the user interfaces save, and
    /// needs no imaging library, so it works on every platform the portable tests run on.
    /// </summary>
    public static class PngComposer
    {
        private static readonly byte[] SIGNATURE = { 137, 80, 78, 71, 13, 10, 26, 10 };

        /// <summary>The images left to right, top aligned, on white where one is shorter than another.</summary>
        public static byte[] SideBySide(IList<byte[]> pngs)
        {
            var images = pngs.Select(Decode).ToList();
            int width = images.Sum(image => image.Width);
            int height = images.Max(image => image.Height);
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = 255;
            int left = 0;
            foreach (var image in images)
            {
                for (int y = 0; y < image.Height; y++)
                    Array.Copy(image.Pixels, y * image.Width * 4, pixels, (y * width + left) * 4, image.Width * 4);
                left += image.Width;
            }
            return Encode(width, height, pixels);
        }

        /// <summary>The images top to bottom, left aligned, on white where one is narrower than another.</summary>
        public static byte[] Stacked(IList<byte[]> pngs)
        {
            var images = pngs.Select(Decode).ToList();
            int width = images.Max(image => image.Width);
            int height = images.Sum(image => image.Height);
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = 255;
            int top = 0;
            foreach (var image in images)
            {
                for (int y = 0; y < image.Height; y++)
                    Array.Copy(image.Pixels, y * image.Width * 4, pixels, (top + y) * width * 4, image.Width * 4);
                top += image.Height;
            }
            return Encode(width, height, pixels);
        }

        /// <summary>
        /// The part of the image <paramref name="width"/> by <paramref name="height"/> pixels at its bottom right
        /// corner, as a screenshot clips a status bar's end; the whole image where it is smaller.
        /// </summary>
        public static byte[] BottomRight(byte[] png, int width, int height)
        {
            return Crop(png, width, height, true);
        }

        /// <summary>
        /// The part of the image <paramref name="width"/> by <paramref name="height"/> pixels at its top left
        /// corner, as a screenshot clips the first rows of a tree; the whole image where it is smaller.
        /// </summary>
        public static byte[] TopLeft(byte[] png, int width, int height)
        {
            return Crop(png, width, height, false);
        }

        private static byte[] Crop(byte[] png, int width, int height, bool bottomRight)
        {
            var image = Decode(png);
            width = Math.Min(width, image.Width);
            height = Math.Min(height, image.Height);
            int left = bottomRight ? image.Width - width : 0, top = bottomRight ? image.Height - height : 0;
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                Array.Copy(image.Pixels, ((top + y) * image.Width + left) * 4, pixels, y * width * 4, width * 4);
            return Encode(width, height, pixels);
        }

        private sealed class Image
        {
            public int Width;
            public int Height;
            public byte[] Pixels;   // RGBA, row by row
        }

        private static Image Decode(byte[] png)
        {
            if (!png.Take(SIGNATURE.Length).SequenceEqual(SIGNATURE))
                throw new InvalidDataException(@"Not a PNG image");
            int width = 0, height = 0, colorType = 0;
            var compressed = new MemoryStream();
            int position = SIGNATURE.Length;
            while (position < png.Length)
            {
                int length = ReadInt(png, position);
                string type = System.Text.Encoding.ASCII.GetString(png, position + 4, 4);
                int data = position + 8;
                if (type == @"IHDR")
                {
                    width = ReadInt(png, data);
                    height = ReadInt(png, data + 4);
                    int bitDepth = png[data + 8];
                    colorType = png[data + 9];
                    int interlace = png[data + 12];
                    if (bitDepth != 8 || (colorType != 2 && colorType != 6) || interlace != 0)
                        throw new InvalidDataException(@"Only 8-bit, non-interlaced RGB and RGBA images are composed");
                }
                else if (type == @"IDAT")
                {
                    compressed.Write(png, data, length);
                }
                else if (type == @"IEND")
                {
                    break;
                }
                position = data + length + 4;
            }

            int bytesPerPixel = colorType == 6 ? 4 : 3;
            int stride = width * bytesPerPixel;
            var raw = new MemoryStream();
            compressed.Position = 0;
            using (var inflater = new ZLibStream(compressed, CompressionMode.Decompress))
                inflater.CopyTo(raw);
            var filtered = raw.ToArray();
            var rows = new byte[height * stride];
            for (int y = 0; y < height; y++)
            {
                int filter = filtered[y * (stride + 1)];
                int source = y * (stride + 1) + 1;
                int row = y * stride;
                for (int x = 0; x < stride; x++)
                {
                    int a = x >= bytesPerPixel ? rows[row + x - bytesPerPixel] : 0;
                    int b = y > 0 ? rows[row - stride + x] : 0;
                    int c = x >= bytesPerPixel && y > 0 ? rows[row - stride + x - bytesPerPixel] : 0;
                    int predictor;
                    switch (filter)
                    {
                        case 0: predictor = 0; break;
                        case 1: predictor = a; break;
                        case 2: predictor = b; break;
                        case 3: predictor = (a + b) / 2; break;
                        case 4: predictor = Paeth(a, b, c); break;
                        default: throw new InvalidDataException(@"Unknown PNG filter " + filter);
                    }
                    rows[row + x] = (byte)(filtered[source + x] + predictor);
                }
            }

            var pixels = new byte[width * height * 4];
            for (int i = 0, j = 0; i < pixels.Length; i += 4, j += bytesPerPixel)
            {
                pixels[i] = rows[j];
                pixels[i + 1] = rows[j + 1];
                pixels[i + 2] = rows[j + 2];
                pixels[i + 3] = bytesPerPixel == 4 ? rows[j + 3] : (byte)255;
            }
            return new Image { Width = width, Height = height, Pixels = pixels };
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        private static byte[] Encode(int width, int height, byte[] pixels)
        {
            var output = new MemoryStream();
            output.Write(SIGNATURE, 0, SIGNATURE.Length);
            var header = new byte[13];
            WriteInt(header, 0, width);
            WriteInt(header, 4, height);
            header[8] = 8;  // bits per channel
            header[9] = 6;  // RGBA
            WriteChunk(output, @"IHDR", header);
            var compressed = new MemoryStream();
            using (var deflater = new ZLibStream(compressed, CompressionLevel.Optimal, true))
            {
                for (int y = 0; y < height; y++)
                {
                    deflater.WriteByte(0);  // no filter
                    deflater.Write(pixels, y * width * 4, width * 4);
                }
            }
            WriteChunk(output, @"IDAT", compressed.ToArray());
            WriteChunk(output, @"IEND", Array.Empty<byte>());
            return output.ToArray();
        }

        private static void WriteChunk(Stream output, string type, byte[] data)
        {
            var bytes = new byte[12 + data.Length];
            WriteInt(bytes, 0, data.Length);
            System.Text.Encoding.ASCII.GetBytes(type, 0, 4, bytes, 4);
            Array.Copy(data, 0, bytes, 8, data.Length);
            WriteInt(bytes, 8 + data.Length, (int)Crc32(bytes, 4, 4 + data.Length));
            output.Write(bytes, 0, bytes.Length);
        }

        private static uint Crc32(byte[] bytes, int start, int count)
        {
            uint crc = 0xFFFFFFFF;
            for (int i = start; i < start + count; i++)
            {
                crc ^= bytes[i];
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }

        private static int ReadInt(byte[] bytes, int index) =>
            (bytes[index] << 24) | (bytes[index + 1] << 16) | (bytes[index + 2] << 8) | bytes[index + 3];

        private static void WriteInt(byte[] bytes, int index, int value)
        {
            bytes[index] = (byte)(value >> 24);
            bytes[index + 1] = (byte)(value >> 16);
            bytes[index + 2] = (byte)(value >> 8);
            bytes[index + 3] = (byte)value;
        }
    }
}
