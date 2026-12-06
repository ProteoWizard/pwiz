/*
 * Original author: Matt Chambers <matt.chambers .@. vanderbilt.edu>
 * AI assistance: Claude Code (Claude Opus 5.5) <noreply .at. anthropic.com>
 *
 * Copyright 2009 Vanderbilt University - Nashville, TN 37232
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

using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Pwiz.Data.Common.Params;
using Pwiz.Data.Common.Cv;
using Pwiz.Data.MsData.Instruments;
using Pwiz.Data.MsData.Processing;
using Pwiz.Data.MsData.Spectra;

namespace Pwiz.SeeMS.Views;

/// <summary>Everything a spectrum or chromatogram says about itself, as a tree of its parameters.</summary>
internal sealed class DetailsWindow : Window
{
    private readonly TreeView _tree = new();

    private DetailsWindow(string title, TreeViewItem root)
    {
        Title = "Details - " + title;
        Width = 560;
        Height = 640;
        root.IsExpanded = true;
        _tree.ItemsSource = new[] { root };

        var copy = new Button { Content = "Copy", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(6) };
        copy.Click += async (_, _) =>
        {
            var text = new StringBuilder();
            AppendText(text, root, 0);
            if (Clipboard != null)
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(Clipboard, text.ToString());
        };
        var panel = new DockPanel();
        DockPanel.SetDock(copy, PanelDock.Bottom);
        panel.Children.Add(copy);
        panel.Children.Add(_tree);
        Content = panel;
    }

    public static DetailsWindow ForSpectrum(SpectrumRow row)
    {
        Spectrum spectrum;
        lock (row.Source.SyncRoot)
            spectrum = row.Source.SpectrumList.GetSpectrum(row.Index, DetailLevel.FullMetadata);

        var root = Node("Spectrum " + spectrum.Id);
        Add(root, Node("Index: " + spectrum.Index.ToString(CultureInfo.CurrentCulture)));
        if (!string.IsNullOrEmpty(spectrum.SpotId))
            Add(root, Node("Spot id: " + spectrum.SpotId));
        Add(root, Node("Default array length: " + spectrum.DefaultArrayLength.ToString(CultureInfo.CurrentCulture)));
        AddParams(root, spectrum.Params);

        if (spectrum.ScanList.Scans.Count > 0 || !spectrum.ScanList.IsEmpty)
        {
            var scanList = Add(root, Node("Scan list"));
            AddParams(scanList, spectrum.ScanList);
            foreach (var scan in spectrum.ScanList.Scans)
            {
                var scanNode = Add(scanList, Node("Scan"));
                if (scan.InstrumentConfiguration != null)
                    AddInstrumentConfiguration(scanNode, scan.InstrumentConfiguration);
                AddParams(scanNode, scan);
                foreach (var window in scan.ScanWindows)
                    AddParams(Add(scanNode, Node("Scan window")), window);
            }
        }

        foreach (var precursor in spectrum.Precursors)
        {
            var node = Add(root, Node(string.IsNullOrEmpty(precursor.SpectrumId) ? "Precursor" : "Precursor (from " + precursor.SpectrumId + ")"));
            AddParams(node, precursor);
            if (!precursor.IsolationWindow.IsEmpty)
                AddParams(Add(node, Node("Isolation window")), precursor.IsolationWindow);
            foreach (var ion in precursor.SelectedIons)
                AddParams(Add(node, Node("Selected ion")), ion);
            if (!precursor.Activation.IsEmpty)
                AddParams(Add(node, Node("Activation")), precursor.Activation);
        }

        foreach (var product in spectrum.Products.Where(p => !p.IsEmpty))
            AddParams(Add(Add(root, Node("Product")), Node("Isolation window")), product.IsolationWindow);

        AddDataProcessing(root, spectrum.DataProcessing);
        return new DetailsWindow(spectrum.Id, root);
    }

    public static DetailsWindow ForChromatogram(ChromatogramRow row)
    {
        Chromatogram chromatogram;
        lock (row.Source.SyncRoot)
            chromatogram = row.Source.ChromatogramList.GetChromatogram(row.Index, DetailLevel.FullMetadata);

        var root = Node("Chromatogram " + chromatogram.Id);
        Add(root, Node("Index: " + chromatogram.Index.ToString(CultureInfo.CurrentCulture)));
        Add(root, Node("Default array length: " + chromatogram.DefaultArrayLength.ToString(CultureInfo.CurrentCulture)));
        AddParams(root, chromatogram.Params);
        if (!chromatogram.Precursor.IsEmpty)
        {
            var node = Add(root, Node("Precursor"));
            AddParams(node, chromatogram.Precursor);
            if (!chromatogram.Precursor.IsolationWindow.IsEmpty)
                AddParams(Add(node, Node("Isolation window")), chromatogram.Precursor.IsolationWindow);
            foreach (var ion in chromatogram.Precursor.SelectedIons)
                AddParams(Add(node, Node("Selected ion")), ion);
            if (!chromatogram.Precursor.Activation.IsEmpty)
                AddParams(Add(node, Node("Activation")), chromatogram.Precursor.Activation);
        }
        if (!chromatogram.Product.IsEmpty)
            AddParams(Add(Add(root, Node("Product")), Node("Isolation window")), chromatogram.Product.IsolationWindow);
        AddDataProcessing(root, chromatogram.DataProcessing);
        return new DetailsWindow(chromatogram.Id, root);
    }

    private static TreeViewItem Node(string header) => new() { Header = header };

    private static TreeViewItem Add(TreeViewItem parent, TreeViewItem child)
    {
        parent.Items.Add(child);
        return child;
    }

    private static string Describe(CVParam param)
    {
        var text = new StringBuilder(param.Name);
        if (!string.IsNullOrEmpty(param.Value))
            text.Append(": ").Append(param.Value);
        if (param.Units != CVID.CVID_Unknown)
            text.Append(' ').Append(CvLookup.CvTermInfo(param.Units).Name);
        return text.ToString();
    }

    private static void AddParams(TreeViewItem parent, ParamContainer container)
    {
        foreach (var group in container.ParamGroups)
            AddParams(Add(parent, Node("Parameter group " + group.Id)), group);
        foreach (var param in container.CVParams)
            Add(parent, Node(Describe(param)));
        foreach (var param in container.UserParams)
        {
            var text = param.Name + (string.IsNullOrEmpty(param.Value) ? string.Empty : ": " + param.Value);
            if (param.Units != CVID.CVID_Unknown)
                text += " " + CvLookup.CvTermInfo(param.Units).Name;
            Add(parent, Node(text));
        }
    }

    private static void AddInstrumentConfiguration(TreeViewItem parent, InstrumentConfiguration configuration)
    {
        var node = Add(parent, Node("Instrument configuration " + configuration.Id));
        AddParams(node, configuration);
        foreach (var component in configuration.ComponentList.OrderBy(c => c.Order))
            AddParams(Add(node, Node(component.Type + " (order " + component.Order.ToString(CultureInfo.CurrentCulture) + ")")), component);
        if (configuration.Software != null)
            Add(node, Node("Software: " + configuration.Software.Id + " " + configuration.Software.Version));
    }

    private static void AddDataProcessing(TreeViewItem parent, DataProcessing? processing)
    {
        if (processing == null || processing.IsEmpty)
            return;
        var node = Add(parent, Node("Data processing " + processing.Id));
        foreach (var method in processing.ProcessingMethods.OrderBy(m => m.Order))
        {
            var methodNode = Add(node, Node("Processing method " + method.Order.ToString(CultureInfo.CurrentCulture) +
                                            (method.Software != null ? " (" + method.Software.Id + ")" : string.Empty)));
            AddParams(methodNode, method);
        }
    }

    private static void AppendText(StringBuilder text, TreeViewItem item, int depth)
    {
        text.Append(' ', depth * 2).Append(item.Header).AppendLine();
        foreach (var child in item.Items.OfType<TreeViewItem>())
            AppendText(text, child, depth + 1);
    }
}
