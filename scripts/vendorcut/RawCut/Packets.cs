using System;
using System.Linq;
using System.Reflection;
using ThermoFisher.CommonCore.Data.Interfaces;

namespace RawCut
{
    /// <summary>
    /// Reads a scan's packet through the SAME view the reader uses (MassSpecDevice.PacketViewer),
    /// so a cut file's packets can be compared byte for byte against the file it came from.
    /// ScanIndex.DataOffset is relative to that view, not to the file - RunHeader.PacketPos reads
    /// 0 even on a genuine Thermo file, so reading the file directly lands in its header.
    /// </summary>
    internal static class Packets
    {
        /// <summary>The packet bytes for one scan, or null if they cannot be reached.</summary>
        public static byte[] Read(IRawDataExtended src, int scan, out string note)
        {
            note = string.Empty;
            object device = DeviceOf(src);
            if (device == null) { note = "no MassSpecDevice"; return null; }

            object index = Call(device, "GetMsScanIndex", scan);
            if (index == null) { note = "no scan index"; return null; }

            object viewer = Member(device, "PacketViewer");
            if (viewer == null) { note = "no PacketViewer"; return null; }

            long offset = Value<long>(index, "DataOffset");
            int count = Value<int>(index, "PacketCount");
            if (count <= 0) { note = $"packet count {count}"; return null; }

            var readBytes = viewer.GetType().GetMethod("ReadBytes",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(long), typeof(int) }, null);
            if (readBytes == null) { note = "no ReadBytes"; return null; }

            try
            {
                note = $"type={Value<object>(index, "PacketType")} offset={offset} count={count}";
                return (byte[])readBytes.Invoke(viewer, new object[] { offset, count });
            }
            catch (Exception ex)
            {
                note = $"read threw {ex.InnerException?.GetType().Name ?? ex.GetType().Name}";
                return null;
            }
        }

        /// <summary>Compares two files' packets for the same scan numbers.</summary>
        public static void Compare(IRawDataExtended a, string nameA, IRawDataExtended b, string nameB,
            int firstScan, int lastScan)
        {
            for (int scan = firstScan; scan <= lastScan; scan++)
            {
                byte[] pa = Read(a, scan, out string na);
                byte[] pb = Read(b, scan, out string nb);
                Console.WriteLine($"-- scan {scan}");
                Console.WriteLine($"   {nameA}: {na}{Header(pa)}");
                Console.WriteLine($"   {nameB}: {nb}{Header(pb)}");
                if (pa == null || pb == null)
                    continue;
                if (pa.Length != pb.Length)
                    Console.WriteLine($"   LENGTH DIFFERS: {pa.Length} vs {pb.Length}");
                int firstDiff = -1;
                for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
                {
                    if (pa[i] != pb[i]) { firstDiff = i; break; }
                }
                Console.WriteLine(firstDiff < 0
                    ? "   bytes identical over the common length"
                    : $"   FIRST DIFFERING BYTE at {firstDiff} (word {firstDiff / 4}): {pa[firstDiff]} vs {pb[firstDiff]}");
            }
        }

        private static string Header(byte[] packet)
        {
            if (packet == null || packet.Length < 32)
                return string.Empty;
            var w = Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(packet, i * 4)).ToArray();
            return $"  [segs={w[0]} profW={w[1]} centW={w[2]} feat=0x{w[3]:X} ndfW={w[4]} expW={w[5]} noiseW={w[6]} dbgW={w[7]}]";
        }

        private static object DeviceOf(IRawDataExtended src)
        {
            for (var type = src.GetType(); type != null; type = type.BaseType)
            {
                var require = type.GetMethod("RequireMassSpec",
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(string) }, null);
                if (require == null)
                    continue;
                try { return require.Invoke(src, new object[] { "packets" }); }
                catch (Exception) { }
            }
            return null;
        }

        private static object Call(object target, string name, params object[] args)
        {
            var method = target.GetType().GetMethod(name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            try { return method?.Invoke(target, args); }
            catch (Exception) { return null; }
        }

        private static object Member(object target, string name)
        {
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (property != null)
                {
                    try { return property.GetValue(target); } catch (Exception) { }
                }
                var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic
                    | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (field != null)
                    return field.GetValue(target);
            }
            return null;
        }

        private static T Value<T>(object target, string name)
        {
            object value = Member(target, name);
            if (value is T typed)
                return typed;
            try { return (T)Convert.ChangeType(value, typeof(T), System.Globalization.CultureInfo.InvariantCulture); }
            catch (Exception) { return default; }
        }
    }
}
