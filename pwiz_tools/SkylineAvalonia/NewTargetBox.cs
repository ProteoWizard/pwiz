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

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using pwiz.Skyline.Model;
using pwiz.Skyline.Model.Proteome;

namespace pwiz.SkylineAvalonia;

/// <summary>
/// The box after the last of the targets where the user types a protein, a peptide or the name of a new list to add, as
/// the blank element at the end of Skyline's Targets tree. While the user types, the proteins and peptides of the
/// background proteome that match are offered in a <see cref="StatementCompletionForm"/>.
/// </summary>
internal sealed class NewTargetBox : TextBox
{
    private readonly StatementCompletionQuery _query;
    private StatementCompletionForm? _form;

    public NewTargetBox()
    {
        PlaceholderText = "New target...";
        ToolTip.SetTip(this, "Type a protein, a peptide sequence or the name of a new peptide list to add");
        _query = new StatementCompletionQuery(action => Dispatcher.UIThread.Post(action));
        _query.ItemsChanged += ShowItems;
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
        LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsFocused && _form is { IsActive: false })
                CloseForm();
        }, DispatcherPriority.Background);
    }

    // The look of a text box, which a subclass does not otherwise get
    protected override Type StyleKeyOverride => typeof(TextBox);

    /// <summary>The document whose background proteome completes the text, or null when none is open.</summary>
    public Func<SrmDocument?>? GetDocument { get; set; }

    /// <summary>Raised with the text of the target to add, when the user presses Enter or chooses an item.</summary>
    public event Action<string>? Entered;

    /// <summary>Raised when the user goes back to the targets without adding one.</summary>
    public event Action? Left;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty && _query != null && GetDocument?.Invoke() is { } document)
            _query.Search(document, Text ?? string.Empty);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _query.Dispose();
        CloseForm();
    }

    private void ShowItems(IList<StatementCompletionItem> items)
    {
        if (items.Count == 0 || string.IsNullOrEmpty(Text) || TopLevel.GetTopLevel(this) is not Window owner)
        {
            CloseForm();
            return;
        }
        bool isNew = _form == null;
        if (_form == null)
        {
            _form = new StatementCompletionForm();
            _form.ItemChosen += item => Enter(item.ToString());
            var form = _form;
            form.Closed += (_, _) =>
            {
                if (ReferenceEquals(_form, form))
                    _form = null;
            };
        }
        _form.SetItems(items);
        // Above the box, which is at the bottom of its panel
        var top = this.PointToScreen(default);
        _form.Position = new PixelPoint(top.X, top.Y - (int)Math.Ceiling(_form.Height * owner.DesktopScaling));
        if (isNew)
            _form.Show(owner);
    }

    private void CloseForm()
    {
        var form = _form;
        _form = null;
        form?.Close();
    }

    private void Enter(string? text)
    {
        _query.Dispose();
        CloseForm();
        if (!string.IsNullOrWhiteSpace(text))
            Entered?.Invoke(text.Trim());
    }

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
            return;
        switch (e.Key)
        {
            case Key.Down when _form != null:
            case Key.Up when _form != null:
                _form.MoveSelection(e.Key == Key.Down);
                break;
            case Key.Up:
                Left?.Invoke();
                break;
            case Key.Enter:
                Enter(_form?.SelectedItem?.ToString() ?? Text);
                break;
            case Key.Tab when _form?.SelectedItem != null:
                Enter(_form.SelectedItem.ToString());
                break;
            case Key.Escape when _form != null:
                _query.Dispose();
                CloseForm();
                break;
            case Key.Escape:
                Text = string.Empty;
                Left?.Invoke();
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
