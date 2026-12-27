/*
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

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// Skyline's 16x16 tree icons. They are bitmaps whose background is magenta, which WinForms'
/// ImageList treats as transparent; here the magenta pixels are made transparent when loaded.
/// </summary>
internal static class NodeIcons
{
    private static readonly Dictionary<string, Bitmap?> Icons = new();

    public static Bitmap? Get(string name)
    {
        if (!Icons.TryGetValue(name, out var icon))
            Icons[name] = icon = Load(name);
        return icon;
    }

    private static Bitmap? Load(string name)
    {
        var uri = new Uri("avares://SkylineAvalonia/Resources/" + name + ".bmp");
        if (!AssetLoader.Exists(uri))
        {
            // Skyline's newer icons are transparent themselves
            uri = new Uri("avares://SkylineAvalonia/Resources/" + name + ".png");
            if (!AssetLoader.Exists(uri))
                return null;
            using var pngStream = AssetLoader.Open(uri);
            return new Bitmap(pngStream);
        }
        using var stream = AssetLoader.Open(uri);
        using var source = new Bitmap(stream);
        var size = source.PixelSize;
        var pixels = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            source.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        // Bgra8888, as Skia decodes bitmaps on every platform Avalonia runs on.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] == 0xFF && pixels[i + 1] == 0x00 && pixels[i + 2] == 0xFF)
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = 0;
        }

        var result = new WriteableBitmap(size, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var buffer = result.Lock();
        for (int row = 0; row < size.Height; ++row)
            Marshal.Copy(pixels, row * size.Width * 4, buffer.Address + row * buffer.RowBytes, size.Width * 4);
        return result;
    }
}
