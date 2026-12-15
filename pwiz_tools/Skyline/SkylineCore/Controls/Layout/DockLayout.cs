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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace pwiz.Skyline.Controls.Layout
{
    /// <summary>
    /// Where a docked window or a pane of windows is: a side of the main window, the document area,
    /// a floating window, or hidden. The names are the ones a ".sky.view" file uses.
    /// </summary>
    public enum DockLayoutState
    {
        Unknown,
        Floating,
        DockTopAutoHide,
        DockLeftAutoHide,
        DockBottomAutoHide,
        DockRightAutoHide,
        Document,
        DockTop,
        DockLeft,
        DockBottom,
        DockRight,
        Hidden
    }

    /// <summary>The side of the pane it splits that a pane takes.</summary>
    public enum DockLayoutAlignment
    {
        Left,
        Right,
        Top,
        Bottom
    }

    /// <summary>
    /// One window of a layout: the string that says which window it is and how it was showing,
    /// and whether it is hidden or floating.
    /// </summary>
    public class DockLayoutContent
    {
        public const double DEFAULT_AUTO_HIDE_PORTION = 0.25;

        public string PersistString { get; set; }
        public double AutoHidePortion { get; set; } = DEFAULT_AUTO_HIDE_PORTION;
        public bool IsHidden { get; set; }
        public bool IsFloating { get; set; }
    }

    /// <summary>
    /// A pane of tabbed windows. <see cref="Contents"/> and <see cref="ActiveContent"/> are indexes in
    /// <see cref="DockLayout.Contents"/>; <see cref="ActiveContent"/> is -1 when no window was active.
    /// </summary>
    public class DockLayoutPane
    {
        public DockLayoutState DockState { get; set; }
        public int ActiveContent { get; set; } = -1;
        public List<int> Contents { get; } = new List<int>();
    }

    /// <summary>
    /// A pane's place in a dock zone or floating window: it takes <see cref="Proportion"/> of the
    /// area <see cref="PrevPane"/> had, on the side <see cref="Alignment"/> names. The first pane
    /// of a zone has no previous pane and takes the whole zone.
    /// </summary>
    public class DockLayoutNestedPane
    {
        public const double DEFAULT_PROPORTION = 0.5;

        public int Pane { get; set; }
        public int PrevPane { get; set; } = -1;
        public DockLayoutAlignment Alignment { get; set; } = DockLayoutAlignment.Right;
        public double Proportion { get; set; } = DEFAULT_PROPORTION;
    }

    /// <summary>The panes docked to one side of the main window, or in its document area.</summary>
    public class DockLayoutZone
    {
        public DockLayoutState DockState { get; set; }
        public int ZOrderIndex { get; set; }
        public List<DockLayoutNestedPane> NestedPanes { get; } = new List<DockLayoutNestedPane>();
    }

    /// <summary>A floating window and the panes in it. Its bounds are in 96-DPI logical units.</summary>
    public class DockLayoutFloatingWindow
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int ZOrderIndex { get; set; }
        public List<DockLayoutNestedPane> NestedPanes { get; } = new List<DockLayoutNestedPane>();
    }

    /// <summary>
    /// A window layout as a ".sky.view" file holds it: the windows, the panes they are tabbed in,
    /// where each pane is docked, and the floating windows. Reads and writes the docking library's
    /// XML format version 1.0, so that any version of Skyline can open a layout another saved.
    /// </summary>
    public class DockLayout
    {
        public const string FORMAT_VERSION = @"1.0";
        public const double DEFAULT_PORTION = 0.25;

        /// <summary>
        /// The share of the main window each side zone takes: a fraction when at most 1, otherwise a
        /// width or height in pixels.
        /// </summary>
        public double DockLeftPortion { get; set; } = DEFAULT_PORTION;
        public double DockRightPortion { get; set; } = DEFAULT_PORTION;
        public double DockTopPortion { get; set; } = DEFAULT_PORTION;
        public double DockBottomPortion { get; set; } = DEFAULT_PORTION;

        /// <summary>Indexes in <see cref="Panes"/>, or -1.</summary>
        public int ActiveDocumentPane { get; set; } = -1;
        public int ActivePane { get; set; } = -1;

        public List<DockLayoutContent> Contents { get; } = new List<DockLayoutContent>();
        public List<DockLayoutPane> Panes { get; } = new List<DockLayoutPane>();
        public List<DockLayoutZone> DockZones { get; } = new List<DockLayoutZone>();
        public List<DockLayoutFloatingWindow> FloatingWindows { get; } = new List<DockLayoutFloatingWindow>();

        /// <summary>The zone for a side of the main window or its document area, or null.</summary>
        public DockLayoutZone GetZone(DockLayoutState dockState)
        {
            return DockZones.FirstOrDefault(zone => zone.DockState == dockState);
        }

        /// <summary>
        /// The pane a window shows in, or -1 for a hidden one. A window can be in two panes, one floating
        /// and one docked, so that it can go back to where it was; its <see cref="DockLayoutContent.IsFloating"/>
        /// says which it is in now.
        /// </summary>
        public int GetShowingPane(int content)
        {
            var dockLayoutContent = Contents[content];
            if (dockLayoutContent.IsHidden)
                return -1;
            for (int i = 0; i < Panes.Count; i++)
            {
                var pane = Panes[i];
                if (pane.Contents.Contains(content) && (pane.DockState == DockLayoutState.Floating) == dockLayoutContent.IsFloating)
                    return i;
            }
            return -1;
        }

        /// <summary>The windows that show in a pane, in tab order.</summary>
        public IEnumerable<int> GetShowingContents(int pane)
        {
            return Panes[pane].Contents.Where(content => GetShowingPane(content) == pane);
        }

        #region Reading

        /// <summary>Reads a layout in any encoding the file declares, as UTF-16 ones from early versions.</summary>
        public static DockLayout Read(Stream stream)
        {
            var root = XDocument.Load(stream).Root;
            if (root == null || root.Name.LocalName != EL.DockPanel)
                throw new InvalidDataException(@"Not a window layout");
            var formatVersion = (string) root.Attribute(ATTR.FormatVersion);
            if (formatVersion != FORMAT_VERSION)
                throw new InvalidDataException(string.Format(@"Unsupported window layout version {0}", formatVersion));

            var layout = new DockLayout
            {
                DockLeftPortion = ReadDouble(root, ATTR.DockLeftPortion, DEFAULT_PORTION),
                DockRightPortion = ReadDouble(root, ATTR.DockRightPortion, DEFAULT_PORTION),
                DockTopPortion = ReadDouble(root, ATTR.DockTopPortion, DEFAULT_PORTION),
                DockBottomPortion = ReadDouble(root, ATTR.DockBottomPortion, DEFAULT_PORTION),
                ActiveDocumentPane = ReadInt(root, ATTR.ActiveDocumentPane, -1),
                ActivePane = ReadInt(root, ATTR.ActivePane, -1)
            };
            foreach (var el in Children(root, EL.Contents, EL.Content))
            {
                layout.Contents.Add(new DockLayoutContent
                {
                    PersistString = (string) el.Attribute(ATTR.PersistString),
                    AutoHidePortion = ReadDouble(el, ATTR.AutoHidePortion, DockLayoutContent.DEFAULT_AUTO_HIDE_PORTION),
                    IsHidden = ReadBool(el, ATTR.IsHidden),
                    IsFloating = ReadBool(el, ATTR.IsFloating)
                });
            }
            foreach (var el in Children(root, EL.Panes, EL.Pane))
            {
                var pane = new DockLayoutPane
                {
                    DockState = ReadEnum(el, ATTR.DockState, DockLayoutState.Unknown),
                    ActiveContent = ReadInt(el, ATTR.ActiveContent, -1)
                };
                pane.Contents.AddRange(Children(el, EL.Contents, EL.Content).Select(content => ReadInt(content, ATTR.RefID, -1)));
                layout.Panes.Add(pane);
            }
            foreach (var el in Children(root, EL.DockZones, EL.DockZone))
            {
                var zone = new DockLayoutZone
                {
                    DockState = ReadEnum(el, ATTR.DockState, DockLayoutState.Unknown),
                    ZOrderIndex = ReadInt(el, ATTR.ZOrderIndex, 0)
                };
                zone.NestedPanes.AddRange(ReadNestedPanes(el));
                layout.DockZones.Add(zone);
            }
            foreach (var el in Children(root, EL.FloatingWindows, EL.FloatingWindow))
            {
                var bounds = ((string) el.Attribute(ATTR.Bounds) ?? string.Empty).Split(',')
                    .Select(part => int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0)
                    .ToArray();
                var window = new DockLayoutFloatingWindow { ZOrderIndex = ReadInt(el, ATTR.ZOrderIndex, 0) };
                if (bounds.Length == 4)
                {
                    window.X = bounds[0];
                    window.Y = bounds[1];
                    window.Width = bounds[2];
                    window.Height = bounds[3];
                }
                window.NestedPanes.AddRange(ReadNestedPanes(el));
                layout.FloatingWindows.Add(window);
            }
            return layout;
        }

        private static IEnumerable<DockLayoutNestedPane> ReadNestedPanes(XElement parent)
        {
            return Children(parent, EL.NestedPanes, EL.Pane).Select(el => new DockLayoutNestedPane
            {
                Pane = ReadInt(el, ATTR.RefID, -1),
                PrevPane = ReadInt(el, ATTR.PrevPane, -1),
                Alignment = ReadEnum(el, ATTR.Alignment, DockLayoutAlignment.Right),
                Proportion = ReadDouble(el, ATTR.Proportion, DockLayoutNestedPane.DEFAULT_PROPORTION)
            });
        }

        private static IEnumerable<XElement> Children(XElement parent, string listName, string itemName)
        {
            var list = parent.Element(listName);
            if (list == null)
                return Enumerable.Empty<XElement>();
            return list.Elements(itemName);
        }

        private static int ReadInt(XElement el, string name, int defaultValue)
        {
            return int.TryParse((string) el.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value
                : defaultValue;
        }

        private static double ReadDouble(XElement el, string name, double defaultValue)
        {
            return double.TryParse((string) el.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value
                : defaultValue;
        }

        private static bool ReadBool(XElement el, string name)
        {
            return bool.TryParse((string) el.Attribute(name), out bool value) && value;
        }

        private static TEnum ReadEnum<TEnum>(XElement el, string name, TEnum defaultValue) where TEnum : struct
        {
            return Enum.TryParse((string) el.Attribute(name), out TEnum value) ? value : defaultValue;
        }

        #endregion

        #region Writing

        /// <summary>Writes the layout as UTF-8 without a byte order mark, as Skyline has always saved it.</summary>
        public void Write(Stream stream)
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                Indent = true,
                IndentChars = @"  "
            };
            using var writer = XmlWriter.Create(stream, settings);
            writer.WriteStartDocument();
            writer.WriteComment(@"DigitalRune Docking Windows configuration file.");
            writer.WriteComment(@"!!! AUTOMATICALLY GENERATED CONTENT. DO NOT MODIFY !!!");
            writer.WriteStartElement(EL.DockPanel);
            writer.WriteAttributeString(ATTR.FormatVersion, FORMAT_VERSION);
            writer.WriteAttributeString(ATTR.DockLeftPortion, Format(DockLeftPortion));
            writer.WriteAttributeString(ATTR.DockRightPortion, Format(DockRightPortion));
            writer.WriteAttributeString(ATTR.DockTopPortion, Format(DockTopPortion));
            writer.WriteAttributeString(ATTR.DockBottomPortion, Format(DockBottomPortion));
            writer.WriteAttributeString(ATTR.ActiveDocumentPane, Format(ActiveDocumentPane));
            writer.WriteAttributeString(ATTR.ActivePane, Format(ActivePane));

            writer.WriteStartElement(EL.Contents);
            writer.WriteAttributeString(ATTR.Count, Format(Contents.Count));
            for (int i = 0; i < Contents.Count; i++)
            {
                var content = Contents[i];
                writer.WriteStartElement(EL.Content);
                writer.WriteAttributeString(ATTR.ID, Format(i));
                writer.WriteAttributeString(ATTR.PersistString, content.PersistString);
                writer.WriteAttributeString(ATTR.AutoHidePortion, Format(content.AutoHidePortion));
                writer.WriteAttributeString(ATTR.IsHidden, Format(content.IsHidden));
                writer.WriteAttributeString(ATTR.IsFloating, Format(content.IsFloating));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();

            writer.WriteStartElement(EL.Panes);
            writer.WriteAttributeString(ATTR.Count, Format(Panes.Count));
            for (int i = 0; i < Panes.Count; i++)
            {
                var pane = Panes[i];
                writer.WriteStartElement(EL.Pane);
                writer.WriteAttributeString(ATTR.ID, Format(i));
                writer.WriteAttributeString(ATTR.DockState, pane.DockState.ToString());
                writer.WriteAttributeString(ATTR.ActiveContent, Format(pane.ActiveContent));
                writer.WriteStartElement(EL.Contents);
                writer.WriteAttributeString(ATTR.Count, Format(pane.Contents.Count));
                for (int j = 0; j < pane.Contents.Count; j++)
                {
                    writer.WriteStartElement(EL.Content);
                    writer.WriteAttributeString(ATTR.ID, Format(j));
                    writer.WriteAttributeString(ATTR.RefID, Format(pane.Contents[j]));
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            writer.WriteEndElement();

            writer.WriteStartElement(EL.DockZones);
            for (int i = 0; i < DockZones.Count; i++)
            {
                var zone = DockZones[i];
                writer.WriteStartElement(EL.DockZone);
                writer.WriteAttributeString(ATTR.ID, Format(i));
                writer.WriteAttributeString(ATTR.DockState, zone.DockState.ToString());
                writer.WriteAttributeString(ATTR.ZOrderIndex, Format(zone.ZOrderIndex));
                WriteNestedPanes(writer, zone.NestedPanes);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();

            writer.WriteStartElement(EL.FloatingWindows);
            writer.WriteAttributeString(ATTR.Count, Format(FloatingWindows.Count));
            for (int i = 0; i < FloatingWindows.Count; i++)
            {
                var window = FloatingWindows[i];
                writer.WriteStartElement(EL.FloatingWindow);
                writer.WriteAttributeString(ATTR.ID, Format(i));
                writer.WriteAttributeString(ATTR.Bounds, string.Join(@", ",
                    new[] { window.X, window.Y, window.Width, window.Height }.Select(Format)));
                writer.WriteAttributeString(ATTR.ZOrderIndex, Format(window.ZOrderIndex));
                WriteNestedPanes(writer, window.NestedPanes);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        private static void WriteNestedPanes(XmlWriter writer, IList<DockLayoutNestedPane> nestedPanes)
        {
            writer.WriteStartElement(EL.NestedPanes);
            writer.WriteAttributeString(ATTR.Count, Format(nestedPanes.Count));
            for (int i = 0; i < nestedPanes.Count; i++)
            {
                var nestedPane = nestedPanes[i];
                writer.WriteStartElement(EL.Pane);
                writer.WriteAttributeString(ATTR.ID, Format(i));
                writer.WriteAttributeString(ATTR.RefID, Format(nestedPane.Pane));
                writer.WriteAttributeString(ATTR.PrevPane, Format(nestedPane.PrevPane));
                writer.WriteAttributeString(ATTR.Alignment, nestedPane.Alignment.ToString());
                writer.WriteAttributeString(ATTR.Proportion, Format(nestedPane.Proportion));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }

        private static string Format(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Format(double value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static string Format(bool value)
        {
            // As the docking library writes them
            return value ? @"True" : @"False";
        }

        #endregion

        // ReSharper disable InconsistentNaming
        private static class EL
        {
            public const string DockPanel = @"DockPanel";
            public const string Contents = @"Contents";
            public const string Content = @"Content";
            public const string Panes = @"Panes";
            public const string Pane = @"Pane";
            public const string DockZones = @"DockZones";
            public const string DockZone = @"DockZone";
            public const string NestedPanes = @"NestedPanes";
            public const string FloatingWindows = @"FloatingWindows";
            public const string FloatingWindow = @"FloatingWindow";
        }

        private static class ATTR
        {
            public const string FormatVersion = @"FormatVersion";
            public const string DockLeftPortion = @"DockLeftPortion";
            public const string DockRightPortion = @"DockRightPortion";
            public const string DockTopPortion = @"DockTopPortion";
            public const string DockBottomPortion = @"DockBottomPortion";
            public const string ActiveDocumentPane = @"ActiveDocumentPane";
            public const string ActivePane = @"ActivePane";
            public const string Count = @"Count";
            public const string ID = @"ID";
            public const string RefID = @"RefID";
            public const string PersistString = @"PersistString";
            public const string AutoHidePortion = @"AutoHidePortion";
            public const string IsHidden = @"IsHidden";
            public const string IsFloating = @"IsFloating";
            public const string DockState = @"DockState";
            public const string ActiveContent = @"ActiveContent";
            public const string ZOrderIndex = @"ZOrderIndex";
            public const string PrevPane = @"PrevPane";
            public const string Alignment = @"Alignment";
            public const string Proportion = @"Proportion";
            public const string Bounds = @"Bounds";
        }
        // ReSharper restore InconsistentNaming
    }
}
