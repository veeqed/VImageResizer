using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MessageBox = System.Windows.Forms.MessageBox;
using WinForms = System.Windows.Forms;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Input;

namespace VResizer
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private sealed class ImageItem
        {
            public string FullPath { get; set; } = "";
            public string Name { get; set; } = "";
            public string Extension { get; set; } = "";
            public long SizeKb { get; set; }
            public string LastWriteTime { get; set; } = "";
            public int Width { get; set; }
            public int Height { get; set; }
            public string Dimensions => (Width > 0 && Height > 0) ? $"{Width} x {Height}" : "";
        }

        private readonly ObservableCollection<ImageItem> _items = new();
        private string? _currentFolder;
        private static readonly Regex _digitsOnly = new Regex(@"^\d+$");
        public MainWindow()
        {
            InitializeComponent();
            ImagesGrid.ItemsSource = _items;
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new WinForms.FolderBrowserDialog
            {
                Description = "Select folder containing images",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };

            var result = dialog.ShowDialog();
            if (result != WinForms.DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
                return;

            _currentFolder = dialog.SelectedPath;
            LoadFolder(_currentFolder);
        }

        private void LoadFolder(string folder)
        {
            _items.Clear();
            PreviewImage.Source = null;

            var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg" };

            var files = Directory.EnumerateFiles(folder)
                                 .Where(f => exts.Contains(Path.GetExtension(f)))
                                 .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var path in files)
            {
                var fi = new FileInfo(path);

                int width = 0;
                int height = 0;

                try
                {
                    // โหลดแบบไม่ล็อกไฟล์ และอ่านขนาดรูป
                    var bmp = LoadBitmapNoLock(path);
                    width = bmp.PixelWidth;
                    height = bmp.PixelHeight;
                }
                catch
                {
                    // ถ้าไฟล์เสีย/อ่านไม่ได้ ให้เป็น 0 ไว้
                }
                _items.Add(new ImageItem
                {
                    FullPath = path,
                    Name = fi.Name,
                    Extension = fi.Extension.TrimStart('.').ToUpperInvariant(),
                    SizeKb = Math.Max(1, (long)Math.Round(fi.Length / 1024.0)),
                    LastWriteTime = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    Width = width,
                    Height = height
                });
            }

            StatusTextBlock.Text = $"Loaded: {_items.Count} images";
            ProgressBar.Value = 0;
            ProgressBar.Maximum = Math.Max(1, _items.Count);
        }

        private void ImagesGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (ImagesGrid.SelectedItem is not ImageItem item) return;

            try
            {
                // Load without locking the file
                var bmp = LoadBitmapNoLock(item.FullPath);
                PreviewImage.Source = bmp;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Preview failed:\n{ex.Message}");
            }
        }

        private async void ResizeAll_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentFolder) || _items.Count == 0)
            {
                MessageBox.Show("กรุณาเลือกโฟลเดอร์ที่มีรูปก่อน");
                return;
            }

            if (!int.TryParse(ResizePercentTextBox.Text, out var percent) || percent <= 0 || percent >= 1000)
            {
                MessageBox.Show("Resize (%) ไม่ถูกต้อง เช่น 50");
                return;
            }

            double scale = percent / 100.0;
            string outFolder = Path.Combine(_currentFolder, $"resized_{percent}pct");
            Directory.CreateDirectory(outFolder);

            ProgressBar.Value = 0;
            StatusTextBlock.Text = "Resizing...";

            // ทำงานบน background thread
            await Task.Run(() =>
            {
                int done = 0;
                foreach (var item in _items)
                {
                    var src = LoadBitmapNoLock(item.FullPath);
                    var resized = ResizeBitmap(src, scale);

                    string outPath = Path.Combine(outFolder, Path.GetFileName(item.FullPath));
                    SaveBitmapSourceToFile(resized, outPath);

                    done++;
                    Dispatcher.Invoke(() =>
                    {
                        ProgressBar.Value = done;
                        StatusTextBlock.Text = $"Resized {done}/{_items.Count}";
                    });
                }
            });

            string outFolderFull = Path.GetFullPath(outFolder);
            StatusTextBlock.Text = $"Done. Output: {outFolderFull}";

            var result = System.Windows.MessageBox.Show(
            $"เสร็จแล้ว\nOutput folder:\n{outFolderFull}\n\nต้องการเปิดโฟลเดอร์นี้ไหม?",
            "Resize Complete",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{outFolderFull}\"",
                    UseShellExecute = true
                });
            }
        }

        private static BitmapSource LoadBitmapNoLock(string path)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // ไม่ล็อกไฟล์
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        private static BitmapSource ResizeBitmap(BitmapSource source, double scale)
        {
            var transform = new ScaleTransform(scale, scale);
            var tb = new TransformedBitmap(source, transform);
            tb.Freeze();
            return tb;
        }

        private static void SaveBitmapSourceToFile(BitmapSource bitmap, string outputPath)
        {
            BitmapEncoder encoder;
            var ext = Path.GetExtension(outputPath).ToLowerInvariant();

            if (ext == ".jpg" || ext == ".jpeg")
            {
                var jpg = new JpegBitmapEncoder { QualityLevel = 90 };
                encoder = jpg;
            }
            else
            {
                encoder = new PngBitmapEncoder();
            }

            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write);
            encoder.Save(fs);
        }

        private void ResizePercentTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !_digitsOnly.IsMatch(e.Text); // กันไม่ให้พิมพ์ตัวไม่ใช่เลข
        }

        private void ResizePercentTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(System.Windows.DataFormats.UnicodeText))
            {
                var text = e.DataObject.GetData(System.Windows.DataFormats.UnicodeText) as string ?? "";
                if (!_digitsOnly.IsMatch(text)) e.CancelCommand();
            }
            else
            {
                e.CancelCommand();
            }
        }

        // กันค่าว่าง / 0 และ clamp ช่วง (ตัวอย่าง 1..1000)
        private void ResizePercentTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ResizePercentTextBox == null) return;
            if (string.IsNullOrWhiteSpace(ResizePercentTextBox.Text)) return;

            if (!int.TryParse(ResizePercentTextBox.Text, out var v))
                ResizePercentTextBox.Text = "50";
            else
                ResizePercentTextBox.Text = Math.Clamp(v, 1, 1000).ToString();
        }

        private int GetPercent()
        {
            if (!int.TryParse(ResizePercentTextBox.Text, out var v)) return 50;
            return Math.Clamp(v, 1, 1000);
        }

        private void SetPercent(int v) => ResizePercentTextBox.Text = Math.Clamp(v, 1, 1000).ToString();

        private void IncPercent_Click(object sender, RoutedEventArgs e) => SetPercent(GetPercent() + 1);
        private void DecPercent_Click(object sender, RoutedEventArgs e) => SetPercent(GetPercent() - 1);

        
    }
}