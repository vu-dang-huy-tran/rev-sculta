using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace RevSculta;

internal sealed class CodeEditor : Window
{
    static readonly IBrush Ink = Brush.Parse("#19253a"), Muted = Brush.Parse("#5e7089"),
        Accent = Brush.Parse("#3658e8"), Edge = Brush.Parse("#dae2ee"), Navy = Brush.Parse("#162236"),
        Warning = Brush.Parse("#a23820"), Amber = Brush.Parse("#d26b25"), Green = Brush.Parse("#099674");
    static readonly string SaveShortcut = OperatingSystem.IsMacOS() ? "Cmd+S" : "Ctrl+S";
    static readonly string[] Formats = ["GLB", "STL", "OBJ", "3MF", "STEP"];

    readonly string file, folder;
    readonly OrbitView view = new();
    readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox format = new() { ItemsSource = Formats, SelectedIndex = 0, Width = 86, Height = 36 };
    readonly Border indicator = new() { Width = 8, Height = 8, CornerRadius = new CornerRadius(4) };
    internal readonly TextBlock Status = new()
    {
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        FontSize = 13, Margin = new Thickness(10, 0, 12, 0)
    };
    internal readonly TextBox Code = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap,
        VerticalContentAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(0),
        FontFamily = new FontFamily("Menlo,DejaVu Sans Mono,Liberation Mono,Consolas,monospace"),
        FontSize = 13, Foreground = Brush.Parse("#e4edff"), Background = Navy, CaretBrush = Brushes.White,
        SelectionBrush = Brush.Parse("#365794"), Padding = new Thickness(14, 12)
    };

    string disk, saved, details = "Press F5 to validate the current code.";
    bool busy, confirming, closeApproved;

    public CodeEditor(string filePath)
    {
        file = Path.GetFullPath(filePath);
        folder = Path.GetDirectoryName(file)!;
        if (new FileInfo(file).Length > 16 * 1024 * 1024)
            throw new InvalidDataException("The script exceeds the 16 MB limit.");
        disk = File.ReadAllText(file);
        Code.Text = disk;
        saved = Code.Text ?? "";

        Width = 1140;
        Height = 760;
        MinWidth = 820;
        MinHeight = 510;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        RequestedThemeVariant = ThemeVariant.Light;
        Background = Brush.Parse("#f2f5fa");
        Foreground = Ink;
        Content = LayoutEditor();
        Code.TextChanging += (_, _) => UpdateTitle();
        UpdateTitle();
        AddHandler(KeyDownEvent, Shortcut, RoutingStrategies.Tunnel);
        Closing += ConfirmClose;
        Opened += async (_, _) =>
        {
            if (Owner is Window parent) Icon = parent.Icon;
            Code.Focus();
            await Evaluate();
        };
    }

    static T Place<T>(T control, int row = 0, int column = 0) where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        return control;
    }

    static Button MakeButton(string label, bool primary = false)
    {
        var button = new Button
        {
            Content = label, Height = 36, CornerRadius = new CornerRadius(7),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(13, 0), FontSize = 13, FontWeight = FontWeight.SemiBold,
            Background = primary ? Accent : Brushes.White, Foreground = primary ? Brushes.White : Ink,
            BorderBrush = primary ? Accent : Edge, BorderThickness = new Thickness(1)
        };
        if (primary) button.Classes.Add("accent");
        return button;
    }

    Button ActionButton(string label, string tip, Func<Task> click, bool primary = false)
    {
        var button = MakeButton(label, primary);
        ToolTip.SetTip(button, tip);
        button.Click += async (_, _) =>
        {
            try { await click(); }
            catch (Exception ex) { await Dialogs.Show(this, label, ex.Message); }
        };
        return button;
    }

    Control LayoutEditor()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(Code, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(Code, ScrollBarVisibility.Auto);
        ToolTip.SetTip(format, "Export format");
        actions.Children.Add(ActionButton("Folder", "Open the project folder", OpenFolder));
        actions.Children.Add(ActionButton("Copy for LLM", "Copy code without large mesh arrays", Copy));
        actions.Children.Add(ActionButton("Save", $"Save the script ({SaveShortcut})", Save));
        actions.Children.Add(ActionButton("Preview", "Validate the code and refresh the view (F5)", () => Evaluate()));
        actions.Children.Add(format);
        actions.Children.Add(ActionButton("Export…", "Export the current code as a 3D model", Export, true));

        var identity = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Spacing = 2,
            Children =
            {
                new TextBlock { Text = "Sculta editor", FontSize = 18, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = Path.GetFileName(file), FontSize = 13, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        };
        ToolTip.SetTip(identity, file);
        var logo = new Canvas
        {
            Width = 35, Height = 36, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
            Children =
            {
                new ShapePath { Fill = Accent, Data = Geometry.Parse("M17.5,0 L34,9 L17.5,18 L1,9 Z") },
                new ShapePath { Fill = Brush.Parse("#173ab8"), Data = Geometry.Parse("M1,11 L16.5,20 L16.5,36 L1,27 Z") },
                new ShapePath { Fill = Brush.Parse("#7696fc"), Data = Geometry.Parse("M19,20 L34,11 L34,17 L26,22 L26,25 L34,20 L34,27 L19,36 Z") }
            }
        };
        var header = new Border
        {
            Background = Brushes.White, BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 0),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                Children = { logo, Place(identity, column: 1), Place(actions, column: 2) }
            }
        };
        var source = new Border
        {
            Background = Navy, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Child = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Dark, Child = Code }
        };
        var split = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        var reset = MakeButton("Reset view");
        reset.Click += (_, _) => view.Reset();
        var preview = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(10),
            BorderBrush = Edge, BorderThickness = new Thickness(1),
            Child = new Grid
            {
                RowDefinitions = new RowDefinitions("54,*,Auto"),
                Children =
                {
                    new Grid
                    {
                        Margin = new Thickness(16, 0, 10, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        Children =
                        {
                            new TextBlock { Text = "3D preview", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold },
                            Place(reset, column: 1)
                        }
                    },
                    Place(view, 1),
                    Place(new TextBlock
                    {
                        Text = "Edit a dimension and press F5 to preview. Drag to rotate, scroll to zoom, or Shift-drag to pan.",
                        Margin = new Thickness(15, 11), FontSize = 13, Foreground = Muted, TextWrapping = TextWrapping.Wrap
                    }, 2)
                }
            }
        };
        var panes = new Grid
        {
            Margin = new Thickness(16, 16, 16, 0), ColumnDefinitions = new ColumnDefinitions("1.06*,12,*"),
            Children = { source, Place(split, column: 1), Place(preview, column: 2) }
        };
        panes.ColumnDefinitions[0].MinWidth = 305;
        panes.ColumnDefinitions[2].MinWidth = 280;

        var report = ActionButton("Validation report", "View the latest Sculta report",
            () => Dialogs.Show(this, "Sculta validation report", details));
        var footer = new Grid
        {
            Margin = new Thickness(20, 0), ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Children = { indicator, Place(Status, column: 1), Place(report, column: 2) }
        };
        return new Grid
        {
            RowDefinitions = new RowDefinitions("72,*,58"),
            Background = Brush.Parse("#f2f5fa"),
            Children = { header, Place(panes, 1), Place(footer, 2) }
        };
    }

    string Source => Code.Text ?? "";
    bool Dirty => Source != saved;

    void UpdateTitle()
    {
        Title = (Dirty ? "• " : "") + Path.GetFileName(file) + "  ·  RevSculta";
        if (!busy)
            SetStatus(Dirty ? $"Unsaved changes · F5 to preview · {SaveShortcut} to save" : "Press F5 to refresh the preview.");
    }

    void SetStatus(string text, bool warning = false, bool processing = false)
    {
        Status.Text = text;
        ToolTip.SetTip(Status, text);
        Status.Foreground = warning ? Warning : Ink;
        indicator.Background = warning ? Amber : processing ? Accent : Green;
    }

    void SetBusy(bool value)
    {
        busy = value;
        actions.IsEnabled = !value;
        Code.IsReadOnly = value;
    }

    internal async Task Evaluate(string? target = null)
    {
        if (busy) return;
        SetBusy(true);
        var temporary = Path.Combine(Path.GetTempPath(), $"revsculta-{Guid.NewGuid():N}.glb");
        try
        {
            SetStatus(target == null ? "Rendering preview…" : "Exporting model…", processing: true);
            var result = await Engine.Run(folder, Source, target ?? temporary);
            details = result.Details;
            if (target == null)
            {
                var preview = await Task.Run(() => Model.Open(temporary));
                view.Show(preview);
            }
            SetStatus((target == null ? "" : Path.GetFileName(target) + " exported · ") + result.Summary, !result.Ok);
        }
        catch (Exception ex)
        {
            details = ex.Message;
            SetStatus((target == null ? "Preview unchanged." : "Export failed.") +
                " Open the validation report for details.", true);
        }
        finally
        {
            SetBusy(false);
            if (target == null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    async Task<bool> Save()
    {
        if (busy) return false;
        SetBusy(true);
        string? temporary = null;
        try
        {
            bool exists = File.Exists(file);
            var destination = exists ? File.ResolveLinkTarget(file, true)?.FullName ?? file : file;
            if (exists && await File.ReadAllTextAsync(destination) != disk &&
                !await Dialogs.Confirm(this, "File changed on disk",
                    "Another application changed this file. Overwrite those changes?", "Overwrite")) return false;
            if (!exists && !await Dialogs.Confirm(this, "File missing",
                    "The original file has been removed. Save a new copy at the same location?", "Save copy")) return false;

            // Keep the original in place until the complete replacement is on disk.
            temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".revsculta-{Guid.NewGuid():N}.tmp");
            string text = Source;
            await File.WriteAllTextAsync(temporary, text);
            if (exists && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(destination));
            File.Move(temporary, destination, exists);
            saved = disk = text;
            UpdateTitle();
            SetStatus("Script saved. Press F5 to refresh the preview.");
            return true;
        }
        catch (Exception ex)
        {
            await Dialogs.Show(this, "Could not save script", ex.Message);
            return false;
        }
        finally
        {
            SetBusy(false);
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    async Task Copy()
    {
        var clipboard = Clipboard ?? throw new InvalidOperationException("The system clipboard is unavailable.");
        string code = Source;
        int cut = code.IndexOf("# --- MESH DATA |", StringComparison.Ordinal);
        if (cut < 0) cut = code.IndexOf("# --- NETZDATEN |", StringComparison.Ordinal);
        bool excerpt = cut > 0 && code.Length > 35_000;
        if (excerpt)
            code = "# Edit only this section. Leave the mesh data at the end of the file unchanged.\n" + code[..cut];
        await clipboard.SetTextAsync(code);
        SetStatus(excerpt ? "Copied the editable section without large mesh arrays." :
            code.Contains("load(") ? "Code copied. The script also needs the meshes folder to run." :
            "Sculta code copied to the clipboard.");
    }

    Task OpenFolder()
    {
        string launcher = OperatingSystem.IsMacOS() ? "open" : OperatingSystem.IsWindows() ? "explorer.exe" : "xdg-open";
        using var process = Process.Start(new ProcessStartInfo(launcher)
        {
            UseShellExecute = false, ArgumentList = { folder }
        });
        return Task.CompletedTask;
    }

    async Task Export()
    {
        if (busy) return;
        string type = format.SelectedItem as string ?? "GLB";
        string extension = type.ToLowerInvariant();
        using var location = await StorageProvider.TryGetFolderFromPathAsync(folder);
        using var selection = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export model as {type}",
            SuggestedStartLocation = location, SuggestedFileName = Path.GetFileNameWithoutExtension(file) + "." + extension,
            DefaultExtension = extension, ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(type) { Patterns = ["*." + extension] }]
        });
        if (selection == null) return;
        string path = selection.TryGetLocalPath() ?? throw new IOException("Choose a local file for the exported model.");
        if (!Path.HasExtension(path))
        {
            path += "." + extension;
            if (File.Exists(path) && !await Dialogs.Confirm(this, "Replace existing model?",
                    $"Replace {Path.GetFileName(path)} with the exported model?", "Replace")) return;
        }
        if (!Path.GetExtension(path).Equals("." + extension, StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.Show(this, "Choose a file extension", $"Use .{extension} for {type} or select a different export format.");
            return;
        }
        string meshes = Path.Combine(folder, "meshes") + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(path).StartsWith(meshes, StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.Show(this, "Choose another folder", "The meshes folder is reserved for project geometry.");
            return;
        }
        await Evaluate(path);
    }

    async void Shortcut(object? sender, KeyEventArgs e)
    {
        if (busy || confirming) return;
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            await Evaluate();
        }
        else if (e.Key == Key.S && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            await Save();
        }
    }

    enum Choice { Cancel, Discard, Save }

    async void ConfirmClose(object? sender, WindowClosingEventArgs e)
    {
        if (closeApproved) return;
        if (busy || confirming) { e.Cancel = true; return; }
        if (!Dirty) return;
        e.Cancel = true;
        confirming = true;
        try
        {
            var dialog = new Window
            {
                Title = "Unsaved changes", WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 430, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
                Background = Brushes.White, Foreground = Ink, RequestedThemeVariant = ThemeVariant.Light
            };
            var cancel = MakeButton("Cancel");
            var discard = MakeButton("Discard");
            var save = MakeButton("Save", true);
            cancel.IsCancel = true;
            save.IsDefault = true;
            cancel.Click += (_, _) => dialog.Close(Choice.Cancel);
            discard.Click += (_, _) => dialog.Close(Choice.Discard);
            save.Click += (_, _) => dialog.Close(Choice.Save);
            dialog.Content = new StackPanel
            {
                Margin = new Thickness(22), Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Save changes to {Path.GetFileName(file)}?", TextWrapping = TextWrapping.Wrap,
                        FontWeight = FontWeight.SemiBold, FontSize = 17
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { discard, cancel, save }
                    }
                }
            };
            var option = await dialog.ShowDialog<Choice>(this);
            if (option == Choice.Discard || (option == Choice.Save && await Save()))
            {
                closeApproved = true;
                Close();
            }
        }
        finally { confirming = false; }
    }
}
