using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WBTunes.Desktop;

internal static class ArtworkEditor
{
    public static (bool Accepted, byte[]? Image) Show(Window owner, byte[]? existing, string title)
    {
        byte[]? selected = existing;
        var window = new Window { Owner = owner, Title = title, Width = 480, Height = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, AllowDrop = true };
        var root = new DockPanel { Margin = new Thickness(18) };
        window.SetResourceReference(Window.BackgroundProperty, "ToneFFFFFF");
        var hint = new TextBlock { Text = "Drop an image here, or choose an image file", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 14) };
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var browse = new Button { Content = "Choose image…", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        var clear = new Button { Content = "Remove artwork", Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        var apply = new Button { Content = "Apply", IsDefault = true, Padding = new Thickness(16, 7, 16, 7) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0) };
        actions.Children.Add(browse); actions.Children.Add(clear); actions.Children.Add(cancel); actions.Children.Add(apply); DockPanel.SetDock(actions, Dock.Bottom); root.Children.Add(actions);
        var preview = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(224, 224, 224)), BorderThickness = new Thickness(1), Background = new SolidColorBrush(Color.FromRgb(246, 246, 246)), Child = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(10) } };
        var image = (Image)preview.Child; root.Children.Add(preview); window.Content = root;
        void ShowImage(byte[]? bytes) { selected = bytes; image.Source = null; if (bytes == null) return; var bitmap = new BitmapImage(); using var stream = new MemoryStream(bytes); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); image.Source = bitmap; }
        void LoadPath(string path) { var info = new FileInfo(path); if (!info.Exists || info.Length > 20 * 1024 * 1024) throw new InvalidDataException("Choose an image smaller than 20 MB."); ShowImage(File.ReadAllBytes(path)); }
        ShowImage(existing);
        browse.Click += (_, _) => { var picker = new OpenFileDialog { Filter = "Artwork images|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All files|*.*" }; if (picker.ShowDialog(window) == true) try { LoadPath(picker.FileName); } catch (Exception ex) { MessageBox.Show(window, ex.Message, "Artwork"); } };
        clear.Click += (_, _) => ShowImage(null);
        apply.Click += (_, _) => window.DialogResult = true;
        window.DragOver += (_, e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        window.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) try { LoadPath(files[0]); } catch (Exception ex) { MessageBox.Show(window, ex.Message, "Artwork"); } };
        return window.ShowDialog() == true ? (true, selected) : (false, null);
    }
}
