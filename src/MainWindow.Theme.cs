using System.Text.Json;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.ComponentModel;
using System.Globalization;
using Windows.Storage.Streams;
using Windows.Storage.Pickers;
using Windows.Graphics;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Text;
using System.Text.Json.Serialization;
using Windows.Storage;
using Windows.Media;
using Windows.Media.Playback;
using Microsoft.UI.Dispatching;
using DispatcherQueueHandler = Microsoft.UI.Dispatching.DispatcherQueueHandler;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Path = System.IO.Path;
using NAudio.Wave;
using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.CodeDom.Compiler;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Windows.Foundation;
using Resona.Models;
using Resona.Services;
using Resona.Views;
using Resona.Helpers;
using Resona.Converters;
using WinRT.Interop;

namespace Resona;

	// Theme et couleurs : couleur du lecteur, degrades, barre laterale.
	public sealed partial class MainWindow
	{
		private static Color? GetAverageColorCpu(string imagePath)
		{
			// Grosse pochette (ex. 3000 x 3000 integree par yt-dlp) : GDI+ decode l'image ENTIERE (plusieurs centaines de ms) et la cover du lecteur
			// attend ce calcul avant d'apparaitre. Le decodeur Windows (WIC) reduit l'image pendant le decodage (rapide). Repli sur la methode d'origine au moindre souci.
			try
			{
				// Miniature du lecteur deja sur disque (memes teintes, bien plus petite) : couleur quasi immediate apres un relancement.
				string? thumbnail = Resona.Services.PlayerCoverCache.FindThumbnail(imagePath);
				if (thumbnail != null)
				{
					Color? small = GetAverageColorFast(thumbnail);
					if (small.HasValue) return small;
				}
				if (!string.IsNullOrEmpty(imagePath) && new FileInfo(imagePath).Length > 600 * 1024)
				{
					Color? fast = GetAverageColorFast(imagePath);
					if (fast.HasValue) return fast;
				}
			}
			catch
			{
			}
			return GetAverageColorGdi(imagePath);
		}

		// Appele depuis un thread d'arriere-plan uniquement (Task.Run) : l'attente bloquante des operations WinRT y est sans risque.
		private static Color? GetAverageColorFast(string imagePath)
		{
			try
			{
				Windows.Storage.StorageFile file = Windows.Storage.StorageFile.GetFileFromPathAsync(imagePath).GetAwaiter().GetResult();
				using Windows.Storage.Streams.IRandomAccessStream stream = file.OpenAsync(Windows.Storage.FileAccessMode.Read).GetAwaiter().GetResult();
				Windows.Graphics.Imaging.BitmapDecoder decoder = Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream).GetAwaiter().GetResult();
				var transform = new Windows.Graphics.Imaging.BitmapTransform
				{
					ScaledWidth = 16u,
					ScaledHeight = 16u,
					InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant
				};
				Windows.Graphics.Imaging.PixelDataProvider pixels = decoder.GetPixelDataAsync(
					Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
					Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
					transform,
					Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
					Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage).GetAwaiter().GetResult();
				byte[] data = pixels.DetachPixelData();
				int count = (data == null) ? 0 : data.Length / 4;
				if (count < 16) return null;
				long sumB = 0L, sumG = 0L, sumR = 0L;
				for (int i = 0; i < count; i++)
				{
					sumB += data[i * 4];
					sumG += data[i * 4 + 1];
					sumR += data[i * 4 + 2];
				}
				return Color.FromArgb(byte.MaxValue, (byte)(sumR / count), (byte)(sumG / count), (byte)(sumB / count));
			}
			catch
			{
				return null;
			}
		}

		private static Color? GetAverageColorGdi(string imagePath)
		{
			try
			{
				byte[] buffer = File.ReadAllBytes(imagePath);
				using MemoryStream stream = new MemoryStream(buffer);
				using System.Drawing.Image image = System.Drawing.Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
				using System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(8, 8);
				using System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap);
				graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Low;
				graphics.DrawImage(image, 0, 0, 8, 8);
				long num = 0L;
				long num2 = 0L;
				long num3 = 0L;
				for (int i = 0; i < 8; i++)
				{
					for (int j = 0; j < 8; j++)
					{
						System.Drawing.Color pixel = bitmap.GetPixel(j, i);
						num += pixel.R;
						num2 += pixel.G;
						num3 += pixel.B;
					}
				}
				return Color.FromArgb(byte.MaxValue, (byte)(num / 64), (byte)(num2 / 64), (byte)(num3 / 64));
			}
			catch
			{
				return null;
			}
		}

		private static Color? GetAverageColorCached(string imagePath)
		{
			if (string.IsNullOrEmpty(imagePath)) return GetAverageColorCpu(imagePath);
			string key = imagePath;
			try { key = imagePath + "|" + File.GetLastWriteTimeUtc(imagePath).Ticks; } catch { }
			if (_avgColorCache.TryGetValue(key, out Color? cached)) return cached;
			var inflight = _avgColorInflight.GetOrAdd(key, _ => new Lazy<Color?>(() => GetAverageColorCpu(imagePath)));
			Color? result = inflight.Value;
			if (_avgColorCache.Count > 2000) _avgColorCache.Clear();
			_avgColorCache[key] = result;
			_avgColorInflight.TryRemove(key, out _);
			return result;
		}

		private static Color Darken(Color c, double factor)
		{
			return Color.FromArgb(byte.MaxValue, (byte)((double)(int)c.R * factor), (byte)((double)(int)c.G * factor), (byte)((double)(int)c.B * factor));
		}

		// Couleur d'accent des elements du lecteur en grosse cover / mini lecteur (titre, boutons, coeur...) : le fond est la cover floue assombrie
		// (~40 % de la couleur moyenne), donc un accent trop proche de cette couleur ne se voit pas. On garde la teinte de la cover mais on l'eclaircit
		// et on la sature un peu, jusqu'a un contraste suffisant avec le fond.
		private Color BrightenIfNeeded(Color c)
		{
			AccentRgbToHsl(c, out double h, out double s, out double l);
			double bgLum = AccentLuminance(Darken(c, 0.4));
			double targetS = s < 0.12 ? s : Math.Min(1.0, s * 1.2 + 0.08);   // gris / blanc / noir : on reste neutre
			double targetL = Math.Max(l, 0.66);
			Color best = AccentHslToRgb(h, targetS, targetL);
			for (double lightness = targetL; lightness <= 0.9; lightness += 0.03)
			{
				best = AccentHslToRgb(h, targetS, lightness);
				if ((AccentLuminance(best) + 0.05) / (bgLum + 0.05) >= 4.5) break;
			}
			return best;
		}

		private static double AccentLuminance(Color c)
		{
			static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
			return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
		}

		private static void AccentRgbToHsl(Color c, out double h, out double s, out double l)
		{
			double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
			double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
			l = (max + min) / 2.0;
			double d = max - min;
			if (d < 1e-9) { h = 0; s = 0; return; }
			s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
			if (max == r) h = ((g - b) / d + (g < b ? 6 : 0)) / 6.0;
			else if (max == g) h = ((b - r) / d + 2) / 6.0;
			else h = ((r - g) / d + 4) / 6.0;
		}

		private static Color AccentHslToRgb(double h, double s, double l)
		{
			static double Hue(double p, double q, double t)
			{
				if (t < 0) t += 1; if (t > 1) t -= 1;
				if (t < 1.0 / 6) return p + (q - p) * 6 * t;
				if (t < 0.5) return q;
				if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
				return p;
			}
			double r, g, b;
			if (s <= 0) { r = g = b = l; }
			else
			{
				double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
				double p = 2 * l - q;
				r = Hue(p, q, h + 1.0 / 3); g = Hue(p, q, h); b = Hue(p, q, h - 1.0 / 3);
			}
			return Color.FromArgb(byte.MaxValue, (byte)Math.Round(Math.Clamp(r, 0, 1) * 255), (byte)Math.Round(Math.Clamp(g, 0, 1) * 255), (byte)Math.Round(Math.Clamp(b, 0, 1) * 255));
		}

		// Applique (ou retire si brush == null) la couleur de cover sur les textes/icones du volet.
		// Les ressources de RootNav ne sont pas re-evaluees sur des items deja charges : on force en local.
		private bool _navForegroundApplied;

		// Variante "survol" d'une couleur d'accent : plus claire, ou plus sombre si l'accent est deja tres clair.
		private static Color HoverVariant(Color c)
		{
			double luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
			if (luma > 190.0)
			{
				return Color.FromArgb(c.A, (byte)(c.R * 0.7), (byte)(c.G * 0.7), (byte)(c.B * 0.7));
			}
			return Color.FromArgb(c.A, (byte)(c.R + (255 - c.R) * 0.35), (byte)(c.G + (255 - c.G) * 0.35), (byte)(c.B + (255 - c.B) * 0.35));
		}
		private Color? _lastThemeToggleColor;

		private void ApplyNavItemsForeground(Brush? brush)
		{
			if (brush == null && !_navForegroundApplied) return;
			_navForegroundApplied = brush != null;
			void Apply(object? o)
			{
				if (o is not NavigationViewItem item) return;
				if (brush != null) item.Foreground = brush; else item.ClearValue(Control.ForegroundProperty);
				if (item.Icon is IconElement icon)
				{
					if (brush != null) icon.Foreground = brush; else icon.ClearValue(IconElement.ForegroundProperty);
				}
				ApplyToTextBlocks(item, brush);
			}
			foreach (var mi in RootNav.MenuItems) Apply(mi);
			foreach (var fi in RootNav.FooterMenuItems) Apply(fi);
			Apply(RootNav.SettingsItem);
			ApplyPaneToggleForeground(brush);
		}

		// Bouton d'ouverture/fermeture du volet gauche (hamburger) : meme couleur de cover que les items du volet.
		private void ApplyPaneToggleForeground(Brush? brush)
		{
			string[] keys = { "NavigationViewButtonForegroundPointerOver", "NavigationViewButtonForegroundPressed" };
			foreach (string key in keys)
			{
				if (brush != null) RootNav.Resources[key] = brush; else RootNav.Resources.Remove(key);
			}
			foreach (FrameworkElement fe in WalkVisualTree((DependencyObject)RootNav))
			{
				if (fe is Button b && b.Name == "TogglePaneButton")
				{
					if (brush != null) b.Foreground = brush; else b.ClearValue(Control.ForegroundProperty);
					ApplyToTextBlocks(b, brush);
					break;
				}
			}
		}

		private static void ApplyToTextBlocks(DependencyObject parent, Brush? brush)
		{
			int count = VisualTreeHelper.GetChildrenCount(parent);
			for (int i = 0; i < count; i++)
			{
				DependencyObject child = VisualTreeHelper.GetChild(parent, i);
				if (child is TextBlock tb)
				{
					if (brush != null) tb.Foreground = brush; else tb.ClearValue(TextBlock.ForegroundProperty);
				}
				ApplyToTextBlocks(child, brush);
			}
		}

		// Sauvegarde des ressources locales d'origine (le XAML du lecteur définit déjà ButtonBackgroundPointerOver, etc.)
		private readonly Dictionary<string, object?> _darkOverrideBackup = new();
		private readonly Dictionary<string, bool> _overlayThemeState = new();

		// Force la résolution des ThemeResource en basculant le thème de l'élément
		private void ForceRetheme(FrameworkElement element, ElementTheme target)
		{
			element.RequestedTheme = (target == ElementTheme.Dark) ? ElementTheme.Light : ElementTheme.Dark;
			element.RequestedTheme = target;
		}

		private void ApplyOverlayThemeState(FrameworkElement element, bool enable)
		{
			_overlayThemeState.TryGetValue(element.Name, out bool current);
			if (current == enable) return;
			_overlayThemeState[element.Name] = enable;
			SetDarkOverrides(element, enable);
			ForceRetheme(element, enable ? ElementTheme.Dark : ElementTheme.Default);
		}

		// Rafraîchit le thème d'un conteneur une fois visible : un changement de thème fait pendant qu'il était
		// masqué (Collapsed) n'est pas propagé aux ThemeResource de ses boutons (survols restés noirs au démarrage).
		private void RefreshOverlayTheme(FrameworkElement element)
		{
			_overlayThemeState.TryGetValue(element.Name, out bool on);
			ForceRetheme(element, on ? ElementTheme.Dark : ElementTheme.Default);
		}

		private static bool IsWhiteSolidTheme() =>
			App.Settings.Current.Backdrop == AppBackdropStyle.Solid && App.Settings.Current.ThemePresetIndex == 8;

		private void SetDarkOverrides(FrameworkElement element, bool enable)
		{
			if (element == null) return;
			foreach (var (key, a, r, g, b) in DarkOverrideBrushes)
			{
				if (enable)
				{
					if (!_darkOverrideBackup.ContainsKey(element.Name + "|" + key))
					{
						_darkOverrideBackup[element.Name + "|" + key] = element.Resources.TryGetValue(key, out object? existing) ? existing : null;
						element.Resources[key] = new SolidColorBrush(Color.FromArgb(a, r, g, b));
					}
				}
				else
				{
					string backupKey = element.Name + "|" + key;
					if (_darkOverrideBackup.TryGetValue(backupKey, out object? original))
					{
						_darkOverrideBackup.Remove(backupKey);
						if (original != null) element.Resources[key] = original; else element.Resources.Remove(key);
					}
				}
			}
		}

		private void UpdatePlayerButtonsColor()
		{
			if (_isNowPlayingModeActive || _isMiniPlayerMode)
			{
				Color val = BrightenIfNeeded(_lastComputedAvgColor);
				// Thème blanc uni : en grande cover / mini lecteur, on se comporte comme un thème sombre
				// (survols lisibles, fond du mini lecteur sombre) plutôt que le thème clair.
				bool whiteSolidOverlay = App.Settings.Current.Backdrop == AppBackdropStyle.Solid && App.Settings.Current.ThemePresetIndex == 8;
				ElementTheme overlayTheme = whiteSolidOverlay ? ElementTheme.Dark : ElementTheme.Default;
				ApplyOverlayThemeState(PlayerBar, whiteSolidOverlay);
				ApplyOverlayThemeState(MiniPlayerGrid, whiteSolidOverlay);
				
				
				SolidColorBrush val2 = new SolidColorBrush(val);
				Color val3 = Color.FromArgb(byte.MaxValue, (byte)Math.Min(255, val.R + 30), (byte)Math.Min(255, val.G + 30), (byte)Math.Min(255, val.B + 30));
				SolidColorBrush val4 = new SolidColorBrush(val3);
				double num = (0.299 * (double)(int)val.R + 0.587 * (double)(int)val.G + 0.114 * (double)(int)val.B) / 255.0;
				((Control)PrevButton).Foreground = (Brush)val2;
				((Control)NextButton).Foreground = (Brush)val2;
				((Control)NowPlayingTitle).Foreground = (Brush)val2;
				((Control)NowPlayingArtist).Foreground = (Brush)val2;
				if (NowPlayingAlbum != null) ((Control)NowPlayingAlbum).Foreground = (Brush)val2;
				if (NowPlayingFavoriteIcon != null && NowPlayingFavoriteIcon.Glyph != "\ue00b") ((IconElement)NowPlayingFavoriteIcon).Foreground = (Brush)val2;
				if (LyricsIcon != null) ((IconElement)LyricsIcon).Foreground = (Brush)val2;
				if (UpNextIcon != null) UpNextIcon.Foreground = (Brush)val2;
				if (EqualizerIcon != null) EqualizerIcon.Foreground = (Brush)val2;
				if (MiniPlayerIcon != null) MiniPlayerIcon.Foreground = (Brush)val2;
				
				AppWindow appWindow = ((Window)this).AppWindow;
				AppWindowTitleBar titleBar = ((appWindow != null) ? appWindow.TitleBar : null);
				if (titleBar != null)
				{
					titleBar.ButtonForegroundColor = val;
					titleBar.ButtonHoverForegroundColor = val;
					titleBar.ButtonPressedForegroundColor = val;
					titleBar.ButtonHoverBackgroundColor = Color.FromArgb(40, val.R, val.G, val.B);
					titleBar.ButtonPressedBackgroundColor = Color.FromArgb(80, val.R, val.G, val.B);
					titleBar.ButtonInactiveForegroundColor = Color.FromArgb(150, val.R, val.G, val.B);
				}
				if (_lyricsLineCurrent != null)
				{
					Brush lyricsBrush = (App.Settings.Current.Backdrop == AppBackdropStyle.Solid && App.Settings.Current.ThemePresetIndex == 8 && _isNowPlayingModeActive) ? new SolidColorBrush(Colors.White) : (Brush)val2;
					_lyricsLineCurrent.Foreground = lyricsBrush;
					if (_lyricsLinePrev != null) _lyricsLinePrev.Foreground = lyricsBrush;
					if (_lyricsLineNext != null) _lyricsLineNext.Foreground = lyricsBrush;
				}
				
				if (_isNowPlayingModeActive)
				{
					RootNav.Resources["NavigationViewItemForeground"] = val2;
					RootNav.Resources["NavigationViewItemForegroundSelected"] = val2;
					RootNav.Resources["NavigationViewItemForegroundPointerOver"] = val2;
					RootNav.Resources["NavigationViewItemForegroundSelectedPointerOver"] = val2;
					ApplyNavItemsForeground(val2);
				}
				((Control)RepeatButton).Foreground = (Brush)val2;
				((IconElement)RepeatIcon).Foreground = (Brush)val2;
				((UIElement)RepeatIcon).Opacity = ((_playbackMode == PlaybackMode.Off) ? 0.5 : 1.0);
				if (MiniRepeatIcon != (FontIcon)null)
				{
					((UIElement)MiniRepeatIcon).Opacity = ((_playbackMode == PlaybackMode.Off) ? 0.5 : 1.0);
				}
				RepeatOneBadge.Foreground = (Brush)val2;
				((Control)PlayPauseButton).Background = (Brush)val2;
				((FrameworkElement)PlayPauseButton).Resources["ButtonBackgroundPointerOver"] = val4;
				((FrameworkElement)PlayPauseButton).Resources["ButtonBackgroundPressed"] = val4;
				// Les bascules de RequestedTheme forcent un re-theming complet : inutile si la couleur n'a pas change.
				bool colorChanged = !_lastThemeToggleColor.HasValue || _lastThemeToggleColor.Value != val;
				if (colorChanged)
				{
					ElementTheme requestedTheme = ((FrameworkElement)PlayPauseButton).RequestedTheme;
					((FrameworkElement)PlayPauseButton).RequestedTheme = ElementTheme.Dark;
					((FrameworkElement)PlayPauseButton).RequestedTheme = ElementTheme.Light;
					((FrameworkElement)PlayPauseButton).RequestedTheme = requestedTheme;
				}
				((IconElement)PlayPauseIcon).Foreground = (Brush)((num > 0.6) ? new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)0, (byte)0, (byte)0)) : new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue)));
				CurrentTimeText.Foreground = (Brush)val2;
				TotalTimeText.Foreground = (Brush)val2;
				((Panel)CustomProgressFill).Background = (Brush)val2;
				((Microsoft.UI.Xaml.Shapes.Shape)CustomProgressThumbInner).Fill = (Brush)val2;
				((IconElement)LyricsIcon).Foreground = (Brush)val2;
				
				
				((IconElement)VolumeIcon).Foreground = (Brush)val2;
				((Control)VolumeSlider).Foreground = (Brush)val2;
				((FrameworkElement)VolumeSlider).Resources["SliderThumbBackground"] = val2;
				((FrameworkElement)VolumeSlider).Resources["SliderThumbBackgroundPointerOver"] = val4;
				((FrameworkElement)VolumeSlider).Resources["SliderThumbBackgroundPressed"] = val4;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFillPointerOver"] = val4;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFillPressed"] = val4;
				// Theme blanc uni : la partie remplie du volume restait noire (accent du theme blanc).
				// On la met a la couleur de la cover, comme la barre de lecture (base translucide inchangee).
				if (whiteSolidOverlay)
				{
					((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFill"] = val2;
				}
				else
				{
					((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackValueFill");
				}
				// Mini lecteur : la barre de volume suit aussi la couleur de la cover.
				if (MiniVolumeSlider != null)
				{
					((Control)MiniVolumeSlider).Foreground = val2;
					var miniVolRes = ((FrameworkElement)MiniVolumeSlider).Resources;
					miniVolRes["SliderThumbBackground"] = val2;
					miniVolRes["SliderThumbBackgroundPointerOver"] = val4;
					miniVolRes["SliderThumbBackgroundPressed"] = val4;
					miniVolRes["SliderTrackValueFill"] = val2;
					miniVolRes["SliderTrackValueFillPointerOver"] = val4;
					miniVolRes["SliderTrackValueFillPressed"] = val4;
					if (colorChanged)
					{
						ElementTheme miniVolTheme = ((FrameworkElement)MiniVolumeSlider).RequestedTheme;
						((FrameworkElement)MiniVolumeSlider).RequestedTheme = ElementTheme.Dark;
						((FrameworkElement)MiniVolumeSlider).RequestedTheme = ElementTheme.Light;
						((FrameworkElement)MiniVolumeSlider).RequestedTheme = miniVolTheme;
					}
				}
				// Base de la barre de volume : meme translucide que la barre de lecture (CustomProgressTrack),
				// posee explicitement pour ne plus dependre du theme blanc uni (sinon elle restait noire).
				var overlayTrackBase = new SolidColorBrush(Color.FromArgb(0x8C, 255, 255, 255));
				((FrameworkElement)VolumeSlider).Resources["SliderTrackFill"] = overlayTrackBase;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackFillPointerOver"] = overlayTrackBase;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackFillPressed"] = overlayTrackBase;
				if (MiniVolumeSlider != null)
				{
					((FrameworkElement)MiniVolumeSlider).Resources["SliderTrackFill"] = overlayTrackBase;
					((FrameworkElement)MiniVolumeSlider).Resources["SliderTrackFillPointerOver"] = overlayTrackBase;
					((FrameworkElement)MiniVolumeSlider).Resources["SliderTrackFillPressed"] = overlayTrackBase;
					ElementTheme miniTrackTheme = ((FrameworkElement)MiniVolumeSlider).RequestedTheme;
					((FrameworkElement)MiniVolumeSlider).RequestedTheme = ElementTheme.Dark;
					((FrameworkElement)MiniVolumeSlider).RequestedTheme = ElementTheme.Light;
					((FrameworkElement)MiniVolumeSlider).RequestedTheme = miniTrackTheme;
				}
				// Les ressources changees apres le rendu du template ne sont relues qu'apres un changement
				// de theme : on force toujours le rafraichissement du volume (pas seulement si la couleur change).
				{
					ElementTheme volTrackTheme = ((FrameworkElement)VolumeSlider).RequestedTheme;
					((FrameworkElement)VolumeSlider).RequestedTheme = ElementTheme.Dark;
					((FrameworkElement)VolumeSlider).RequestedTheme = ElementTheme.Light;
					((FrameworkElement)VolumeSlider).RequestedTheme = volTrackTheme;
				}
				if (colorChanged)
				{
					ElementTheme requestedTheme2 = ((FrameworkElement)VolumeSlider).RequestedTheme;
					((FrameworkElement)VolumeSlider).RequestedTheme = ElementTheme.Dark;
					((FrameworkElement)VolumeSlider).RequestedTheme = ElementTheme.Light;
					((FrameworkElement)VolumeSlider).RequestedTheme = requestedTheme2;
					_lastThemeToggleColor = val;
				}
				((Microsoft.UI.Xaml.Shapes.Shape)CustomProgressThumbOuter).Fill = (Brush)val2;
				return;
			}
			// Retour au mode normal : on rend leur thème aux conteneurs
			ApplyOverlayThemeState(PlayerBar, false);
			ApplyOverlayThemeState(MiniPlayerGrid, false);
			
			
			SolidColorBrush val5 = new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
			SolidColorBrush val8 = new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)0, (byte)0, (byte)0));
			bool isWhiteSolid = App.Settings.Current.Backdrop == AppBackdropStyle.Solid && App.Settings.Current.ThemePresetIndex == 8;
			// Retour au mode normal : on retire les couleurs de cover posees sur les barres de volume.
			((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackValueFill");
			if (MiniVolumeSlider != null)
			{
				((DependencyObject)MiniVolumeSlider).ClearValue(Control.ForegroundProperty);
				var miniVolResReset = ((FrameworkElement)MiniVolumeSlider).Resources;
				miniVolResReset.Remove("SliderThumbBackground");
				miniVolResReset.Remove("SliderThumbBackgroundPointerOver");
				miniVolResReset.Remove("SliderThumbBackgroundPressed");
				miniVolResReset.Remove("SliderTrackValueFill");
				miniVolResReset.Remove("SliderTrackFill");
				miniVolResReset.Remove("SliderTrackFillPointerOver");
				miniVolResReset.Remove("SliderTrackFillPressed");
				miniVolResReset.Remove("SliderTrackValueFillPointerOver");
				miniVolResReset.Remove("SliderTrackValueFillPressed");
				ElementTheme miniVolThemeReset = ((FrameworkElement)MiniVolumeSlider).RequestedTheme;
				((FrameworkElement)MiniVolumeSlider).RequestedTheme = ElementTheme.Dark;
				((FrameworkElement)MiniVolumeSlider).RequestedTheme = ElementTheme.Light;
				((FrameworkElement)MiniVolumeSlider).RequestedTheme = miniVolThemeReset;
			}
			bool isBlackSolid = App.Settings.Current.Backdrop == AppBackdropStyle.Solid && App.Settings.Current.ThemePresetIndex == 7;
			
			// Base icon brush: black for white theme, white otherwise
			SolidColorBrush iconBrush = isWhiteSolid ? val8 : val5;
			Brush val6 = (Brush)Application.Current.Resources["AppAccentBrush"];
			
			((Control)PrevButton).Foreground = (Brush)iconBrush;
			((Control)NextButton).Foreground = (Brush)iconBrush;
			((Control)NowPlayingTitle).Foreground = (Brush)iconBrush;
			((Control)NowPlayingArtist).Foreground = (Brush)(isWhiteSolid 
				? new SolidColorBrush(Color.FromArgb((byte)165, (byte)0, (byte)0, (byte)0))
				: new SolidColorBrush(Color.FromArgb((byte)165, byte.MaxValue, byte.MaxValue, byte.MaxValue)));
			if (NowPlayingAlbum != null) ((Control)NowPlayingAlbum).Foreground = isWhiteSolid
				? new SolidColorBrush(Color.FromArgb((byte)150, (byte)0, (byte)0, (byte)0))
				: (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
			((Control)RepeatButton).Foreground = (Brush)iconBrush;
			((IconElement)RepeatIcon).Foreground = ((_playbackMode == PlaybackMode.Off) ? ((Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]) : ((Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"]));
			((UIElement)RepeatIcon).Opacity = 1.0;
			RepeatOneBadge.Foreground = val6;
			
			// Play/Pause button
			((Control)PlayPauseButton).Background = val6;
			((IconElement)PlayPauseIcon).Foreground = (Brush)val5;
			((FrameworkElement)PlayPauseButton).Resources.Remove("ButtonBackgroundPointerOver");
			((FrameworkElement)PlayPauseButton).Resources.Remove("ButtonBackgroundPressed");
			if (isBlackSolid)
			{
				((Control)PlayPauseButton).Background = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)40, (byte)40, (byte)40));
				((IconElement)PlayPauseIcon).Foreground = (Brush)val5;
				if (_playbackMode != PlaybackMode.Off)
				{
					((IconElement)RepeatIcon).Foreground = (Brush)val5;
					RepeatOneBadge.Foreground = (Brush)val5;
				}
			}
			else if (isWhiteSolid)
			{
				((Control)PlayPauseButton).Background = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)240, (byte)240, (byte)240));
				((IconElement)PlayPauseIcon).Foreground = (Brush)val8;
				((FrameworkElement)PlayPauseButton).Resources["ButtonBackgroundPointerOver"] = (object)new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)220, (byte)220, (byte)220));
				((FrameworkElement)PlayPauseButton).Resources["ButtonBackgroundPressed"] = (object)new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)200, (byte)200, (byte)200));
				if (_playbackMode != PlaybackMode.Off)
				{
					((IconElement)RepeatIcon).Foreground = (Brush)val8;
					RepeatOneBadge.Foreground = (Brush)val8;
				}
			}
			
			ElementTheme requestedTheme3 = ((FrameworkElement)PlayPauseButton).RequestedTheme;
			((FrameworkElement)PlayPauseButton).RequestedTheme = ElementTheme.Dark;
			((FrameworkElement)PlayPauseButton).RequestedTheme = ElementTheme.Light;
			((FrameworkElement)PlayPauseButton).RequestedTheme = requestedTheme3;
			CurrentTimeText.Foreground = (Brush)iconBrush;
			TotalTimeText.Foreground = (Brush)iconBrush;
			
			// Progress bar
			Brush progressBrush = isWhiteSolid ? (Brush)val8 : (isBlackSolid ? (Brush)val5 : val6);
			((Panel)CustomProgressFill).Background = progressBrush;
			((Microsoft.UI.Xaml.Shapes.Shape)CustomProgressThumbInner).Fill = progressBrush;
			((Microsoft.UI.Xaml.Shapes.Shape)CustomProgressThumbOuter).Fill = progressBrush;
			
			// All right-side icons
			((IconElement)LyricsIcon).Foreground = (Brush)iconBrush;
			
			((IconElement)VolumeIcon).Foreground = (Brush)iconBrush;
			if (NowPlayingFavoriteIcon != null && ((FontIcon)NowPlayingFavoriteIcon).Glyph != "\ue00b") ((IconElement)NowPlayingFavoriteIcon).Foreground = (Brush)iconBrush;
			if (UpNextIcon != null) UpNextIcon.Foreground = (Brush)iconBrush;
			if (EqualizerIcon != null) EqualizerIcon.Foreground = (Brush)iconBrush;
			if (MiniPlayerIcon != null) MiniPlayerIcon.Foreground = (Brush)iconBrush;
			
			// Volume slider
			if (isWhiteSolid)
			{
				SolidColorBrush val9 = new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)60, (byte)60, (byte)60));
				((Control)VolumeSlider).Foreground = (Brush)val8;
				((FrameworkElement)VolumeSlider).Resources["SliderThumbBackground"] = val8;
				((FrameworkElement)VolumeSlider).Resources["SliderThumbBackgroundPointerOver"] = val9;
				((FrameworkElement)VolumeSlider).Resources["SliderThumbBackgroundPressed"] = val9;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFillPointerOver"] = val9;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFillPressed"] = val9;
				// Base de la barre de volume en blanc (la partie remplie reste noire)
				SolidColorBrush volumeTrackBase = new SolidColorBrush(Color.FromArgb(byte.MaxValue, byte.MaxValue, byte.MaxValue, byte.MaxValue));
				((FrameworkElement)VolumeSlider).Resources["SliderTrackFill"] = volumeTrackBase;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackFillPointerOver"] = volumeTrackBase;
				((FrameworkElement)VolumeSlider).Resources["SliderTrackFillPressed"] = volumeTrackBase;
			}
			else
			{
				((DependencyObject)VolumeSlider).ClearValue(Control.ForegroundProperty);
				((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackFill");
				((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackFillPointerOver");
				((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackFillPressed");
				((FrameworkElement)VolumeSlider).Resources.Remove("SliderThumbBackground");
				// App.xaml.cs met les etats PointerOver/Pressed a la meme couleur que l'etat normal (aucune
				// surbrillance) : on fournit une variante de survol propre au volume, derivee de l'accent.
				if (Application.Current.Resources.TryGetValue("SliderThumbBackground", out object? baseObj) && baseObj is SolidColorBrush baseAccent)
				{
					var hoverBrush = new SolidColorBrush(HoverVariant(baseAccent.Color));
					((FrameworkElement)VolumeSlider).Resources["SliderThumbBackgroundPointerOver"] = hoverBrush;
					((FrameworkElement)VolumeSlider).Resources["SliderThumbBackgroundPressed"] = hoverBrush;
					((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFillPointerOver"] = hoverBrush;
					((FrameworkElement)VolumeSlider).Resources["SliderTrackValueFillPressed"] = hoverBrush;
				}
				else
				{
					((FrameworkElement)VolumeSlider).Resources.Remove("SliderThumbBackgroundPointerOver");
					((FrameworkElement)VolumeSlider).Resources.Remove("SliderThumbBackgroundPressed");
					((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackValueFillPointerOver");
					((FrameworkElement)VolumeSlider).Resources.Remove("SliderTrackValueFillPressed");
				}
			}
			
			// Nav pane
			RootNav.Resources.Remove("NavigationViewItemForeground");
			RootNav.Resources.Remove("NavigationViewItemForegroundSelected");
			RootNav.Resources.Remove("NavigationViewItemForegroundPointerOver");
			RootNav.Resources.Remove("NavigationViewItemForegroundSelectedPointerOver");
			_lastThemeToggleColor = null;
			ApplyNavItemsForeground(null);
			ApplyTitleBarButtonColors(App.Settings.Current.Backdrop.IsSolidLike());
			
			// Lyrics
			if (_lyricsLineCurrent != null) 
			{
				Brush normalLyricsBrush = isWhiteSolid ? new SolidColorBrush(Colors.White) : (Brush)Application.Current.Resources["AppAccentBrush"];
				_lyricsLineCurrent.Foreground = normalLyricsBrush;
				if (_lyricsLinePrev != null) _lyricsLinePrev.Foreground = normalLyricsBrush;
				if (_lyricsLineNext != null) _lyricsLineNext.Foreground = normalLyricsBrush;
			}
			ElementTheme requestedTheme4 = ((FrameworkElement)VolumeSlider).RequestedTheme;
			((FrameworkElement)VolumeSlider).RequestedTheme = ElementTheme.Dark;
			((FrameworkElement)VolumeSlider).RequestedTheme = ElementTheme.Light;
			((FrameworkElement)VolumeSlider).RequestedTheme = requestedTheme4;
		}

		private void UpdatePlayerBarColorAsync(Track track)
		{
			ThemePreset themePreset = ThemePresets.Resolve(App.Settings.Current);
			Color themeSurface = ParseHexColor(themePreset.SurfaceHex);
			// Signal "couleur du lecteur appliquee" : la cover du lecteur attend ce travail avant d'apparaitre (voir PlayerCoverReadyTask).
			// L'ancien signal est libere (un nouveau calcul le remplace) pour qu'aucune attente ne reste bloquee.
			_barColorTcs?.TrySetResult();
			var barDone = new TaskCompletionSource();
			_barColorTcs = barDone;
			_barColorTcsTrackId = track.Id;
			Task.Run(delegate
			{
				try
				{
					// Enchainement rapide : si ce son n'est deja plus le courant, on ne lit meme pas la pochette
					if (track.Id != _nowPlayingId) { barDone.TrySetResult(); return; }
					Color? c = GetAverageColorCached(track.CoverArtPath ?? "");
					if (track.Id != _nowPlayingId) { barDone.TrySetResult(); return; }
					bool queued = ((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						try { ApplyPlayerBarColor(track.Id, c, themeSurface); }
						finally { barDone.TrySetResult(); }
					});
					if (!queued) barDone.TrySetResult();
				}
				catch
				{
					barDone.TrySetResult();
				}
			});
		}

		private void ApplyPlayerBarColor(string trackId, Color? avg, Color themeSurface)
		{
			// Son déjà dépassé par un suivant (enchaînement rapide) : inutile d'appliquer sa couleur
			if (trackId != _nowPlayingId) return;
			Color c = (_lastComputedAvgColor = (avg ?? Color.FromArgb(byte.MaxValue, (byte)30, (byte)30, (byte)30)));
			UpdatePlayerButtonsColor();
			Color val = Darken(c, 0.4);
			SolidColorBrush val2 = new SolidColorBrush(Color.FromArgb((byte)0, (byte)0, (byte)0, (byte)0));
			bool flag = App.Settings.Current.Backdrop.IsSolidLike();
			// Gradient du lecteur désactivé : fond uni (couleur de surface) et pas de débordement possible.
			bool innerGradientOn = App.Settings.Current.PlayerGradientEnabled;
			if (App.Settings.Current.PlayerGradientOverflowEnabled & flag & innerGradientOn)
			{
				// Le degrade (couleur + fondu) est dessine par MainWindow.GradientBitmap.cs (UpdateDitheredGradient).
				_playerBarIdleBackground = null;
				((Panel)PlayerBar).Background = (Brush)val2;
				PlayerBar.BorderThickness = new Thickness(0.0);
				((FrameworkElement)PlayerBar).Margin = new Thickness(0.0);
				((UIElement)PlayerGradientOverflow).Visibility = Visibility.Visible;
				((UIElement)PlayerGradientFadeLayer).Visibility = Visibility.Visible;
				ApplyGradientOverflowChrome(enabled: true);
			}
			else
			{
				// Fond uni en attendant le degrade de GradientBitmap.cs (qui prend le relais en barre seule des qu'il est pret).
				_playerBarIdleBackground = flag ? (Brush)new SolidColorBrush(themeSurface) : (Brush)val2;
				((Panel)PlayerBar).Background = _isNowPlayingModeActive ? (Brush)val2 : _playerBarIdleBackground;
				((FrameworkElement)PlayerBar).Margin = new Thickness(0.0);
				((UIElement)PlayerGradientOverflow).Visibility = Visibility.Collapsed;
				((UIElement)PlayerGradientFadeLayer).Visibility = Visibility.Collapsed;
				ApplyGradientOverflowChrome(enabled: false);
			}
			UpdateDitheredGradient(themeSurface);
		}

		private static LinearGradientBrush BuildBackgroundFadeBrush(Color bgColor, double windowHeight, double fadeHeight, double playerH)
		{
			LinearGradientBrush val = new LinearGradientBrush
			{
				StartPoint = new Point(0.5, 0.0),
				EndPoint = new Point(0.5, 1.0)
			};
			double num = windowHeight - playerH - fadeHeight;
			double num2 = Math.Max(0.0, num - 150.0);
			double num3 = num + fadeHeight * 0.4;
			Color color = Color.FromArgb((byte)0, bgColor.R, bgColor.G, bgColor.B);
			((GradientBrush)val).GradientStops.Add(new GradientStop
			{
				Color = color,
				Offset = 0.0
			});
			((GradientBrush)val).GradientStops.Add(new GradientStop
			{
				Color = color,
				Offset = Math.Clamp(num2 / windowHeight, 0.0, 1.0)
			});
			((GradientBrush)val).GradientStops.Add(new GradientStop
			{
				Color = bgColor,
				Offset = Math.Clamp(num / windowHeight, 0.0, 1.0)
			});
			((GradientBrush)val).GradientStops.Add(new GradientStop
			{
				Color = color,
				Offset = Math.Clamp(num3 / windowHeight, 0.0, 1.0)
			});
			((GradientBrush)val).GradientStops.Add(new GradientStop
			{
				Color = color,
				Offset = 1.0
			});
			return val;
		}

		private static void AddSmoothHorizontalStops(LinearGradientBrush brush, Color startColor, Color endColor, double windowWidth)
		{
			((GradientBrush)brush).GradientStops.Add(new GradientStop
			{
				Color = startColor,
				Offset = 0.0
			});
			((GradientBrush)brush).GradientStops.Add(new GradientStop
			{
				Color = endColor,
				Offset = 0.5
			});
			((GradientBrush)brush).GradientStops.Add(new GradientStop
			{
				Color = endColor,
				Offset = 1.0
			});
		}

		private static void AddSmoothVerticalStops(LinearGradientBrush brush, Color rgb, double opaqueUntil, double fadePower)
		{
			for (int i = 0; i <= 48; i++)
			{
				double num = (double)i / 48.0;
				double num2 = ((num <= opaqueUntil) ? 1.0 : Math.Pow(1.0 - (num - opaqueUntil) / (1.0 - opaqueUntil), fadePower));
				((GradientBrush)brush).GradientStops.Add(new GradientStop
				{
					Color = Color.FromArgb((byte)(num2 * 255.0), rgb.R, rgb.G, rgb.B),
					Offset = num
				});
			}
		}

		private static void AddSmoothVerticalStopsFixed(LinearGradientBrush brush, Color rgb, double opaqueHeightPx, double containerHeightPx, double fadePower)
		{
			for (int i = 0; i <= 48; i++)
			{
				double num = (double)i / 48.0;
				double num2 = num * containerHeightPx;
				double num3 = ((num2 <= opaqueHeightPx) ? 1.0 : Math.Pow(1.0 - (num2 - opaqueHeightPx) / (containerHeightPx - opaqueHeightPx), fadePower));
				((GradientBrush)brush).GradientStops.Add(new GradientStop
				{
					Color = Color.FromArgb((byte)(num3 * 255.0), rgb.R, rgb.G, rgb.B),
					Offset = num
				});
			}
		}

		// Ancien calcul des couches de degrade XAML : remplace par MainWindow.GradientBitmap.cs. Methode conservee (vide) car appelee ailleurs.
		private void UpdateGradientOverflowLayout()
		{
		}

		private void UpdateNowPlayingTextMaxWidth()
		{
			if (PlayerBar == (Grid)null || NowPlayingTextContainer == (StackPanel)null || PlayerBar.ColumnDefinitions.Count == 0)
			{
				return;
			}
			bool flag = ((ContentControl)ContentFrame).Content is NowPlayingPage;
			// Colonne toujours en largeur automatique : en mode grosse cover la cover du lecteur est repliee (animation), donc la colonne
			// retrecit et la barre de lecture s'etire en temps reel, avec le meme espace qu'en affichage normal.
			PlayerBar.ColumnDefinitions[0].MinWidth = 0.0;
			PlayerBar.ColumnDefinitions[0].Width = new GridLength(1.0, GridUnitType.Auto);
			double actualWidth = PlayerBar.ColumnDefinitions[0].ActualWidth;
			if (!(actualWidth <= 0.0))
			{
				double num = (flag ? 10 : 68);
				double val = actualWidth - num;
				double val2 = (flag ? 458 : 400);
				val = Math.Max(180.0, Math.Min(val, val2));
				val = flag ? 240.0 : 182.0;   // en grosse cover la cover du lecteur est repliee : le texte gagne sa place (48 + 10 px)
				((FrameworkElement)NowPlayingTextContainer).MaxWidth = val;
			}
		}

		private void ResolveNavigationViewChromeElements()
		{
			RootNav.OpenPaneLength = (Strings.Current.IsFr ? 210 : 160);
			if (_navMainContentGrid != (Grid)null)
			{
				return;
			}
			Grid navMainContentGrid = null;
			double num = 0.0;
			foreach (FrameworkElement item in WalkVisualTree((DependencyObject)RootNav))
			{
				Grid val = item as Grid;
				if (val != null && !(((FrameworkElement)val).Name != "ContentGrid"))
				{
					double num2 = ((FrameworkElement)val).ActualWidth * ((FrameworkElement)val).ActualHeight;
					if (num2 > num)
					{
						num = num2;
						navMainContentGrid = val;
					}
				}
			}
			_navMainContentGrid = navMainContentGrid;
			foreach (FrameworkElement item2 in WalkVisualTree((DependencyObject)RootNav))
			{
				Grid val2 = item2 as Grid;
				if (val2 != null && ((FrameworkElement)val2).Name == "ShadowCaster")
				{
					_navShadowCaster = (UIElement?)(object)val2;
					break;
				}
			}
		}

		private static IEnumerable<FrameworkElement> WalkVisualTree(DependencyObject root)
		{
			int count = VisualTreeHelper.GetChildrenCount(root);
			for (int i = 0; i < count; i++)
			{
				DependencyObject child = VisualTreeHelper.GetChild(root, i);
				FrameworkElement fe = child as FrameworkElement;
				if (fe != null)
				{
					yield return fe;
					foreach (FrameworkElement item in WalkVisualTree((DependencyObject)fe))
					{
						yield return item;
					}
					continue;
				}
				foreach (FrameworkElement item2 in WalkVisualTree(child))
				{
					yield return item2;
				}
			}
		}

		private void AnimateNavItemsText(bool opening)
		{
			IEnumerable<NavigationViewItem> enumerable = RootNav.MenuItems.OfType<NavigationViewItem>().Concat(RootNav.FooterMenuItems.OfType<NavigationViewItem>());
			object settingsItem = RootNav.SettingsItem;
			NavigationViewItem val = settingsItem as NavigationViewItem;
			if (val != null)
			{
				enumerable = enumerable.Append(val);
			}
			foreach (NavigationViewItem item in enumerable)
			{
				ContentPresenter val2 = WalkVisualTree((DependencyObject)item).OfType<ContentPresenter>().FirstOrDefault((ContentPresenter c) => ((FrameworkElement)c).Name == "ContentPresenter");
				if (val2 != (ContentPresenter)null)
				{
					Storyboard val3 = new Storyboard();
					DoubleAnimation val4 = new DoubleAnimation
					{
						To = (opening ? 1 : 0),
						Duration = TimeSpan.FromMilliseconds(opening ? 300 : 150)
					};
					Storyboard.SetTarget((Timeline)(object)val4, (DependencyObject)val2);
					Storyboard.SetTargetProperty((Timeline)(object)val4, "Opacity");
					val3.Children.Add((Timeline)(object)val4);
					val3.Begin();
				}
			}
		}

		private void RootNav_PaneOpening(NavigationView sender, object args)
		{
			AnimateNavItemsText(opening: true);
		}

		private async void RootNav_PaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args)
		{
			if (_isManuallyClosingPane)
			{
				AnimateNavItemsText(opening: false);
				return;
			}
			args.Cancel = true;
			_isManuallyClosingPane = true;
			((UIElement)RootNav).UpdateLayout();
			AnimateNavItemsText(opening: false);
			await Task.Delay(150);
			RootNav.IsPaneOpen = false;
			_isManuallyClosingPane = false;
		}

		private void ApplyNavigationViewChrome(bool enabled)
		{
			ResolveNavigationViewChromeElements();
			object settingsItem = RootNav.SettingsItem;
			NavigationViewItem val = settingsItem as NavigationViewItem;
			if (val != null)
			{
				((ContentControl)val).Content = Strings.Current.CS_Settings;
			}
			if (_navMainContentGrid != (Grid)null)
			{
				_navMainContentGrid.BorderThickness = (enabled ? NavContentBorderHidden : NavContentBorderDefault);
				Grid? navMainContentGrid = _navMainContentGrid;
				object borderBrush;
				if (!enabled)
				{
					object obj = Application.Current.Resources["CardStrokeColorDefaultBrush"];
					borderBrush = ((obj is Brush) ? obj : null) ?? transparentBrush;
				}
				else
				{
					borderBrush = transparentBrush;
				}
				navMainContentGrid.BorderBrush = (Brush)borderBrush;
			}
			if (_navShadowCaster != (UIElement)null)
			{
				_navShadowCaster.Visibility = (Visibility)(enabled ? 1 : 0);
			}
		}

		private void ApplyGradientOverflowChrome(bool enabled)
		{
			ApplyNavigationViewChrome(enabled: true);
			((FrameworkElement)RootNav).Resources["NavigationViewContentGridBorderThickness"] = NavContentBorderHidden;
			((FrameworkElement)RootNav).Resources["NavigationViewMinimalContentGridBorderThickness"] = NavContentBorderHidden;
			((FrameworkElement)RootNav).Resources["NavigationViewContentGridBorderBrush"] = transparentBrush;
			((FrameworkElement)RootNav).Resources["NavigationViewContentGridCornerRadius"] = (object)new CornerRadius(0.0);
			if (!enabled)
			{
				((FrameworkElement)PlayerBar).Margin = new Thickness(0.0);
			}
		}

		private double GetNavPaneWidth()
		{
			NavigationViewDisplayMode displayMode = RootNav.DisplayMode;
			if ((int)displayMode != 1)
			{
				if ((int)displayMode == 2)
				{
					return RootNav.OpenPaneLength;
				}
				return 0.0;
			}
			return RootNav.CompactPaneLength;
		}

		public void ApplyGradientOverflowSetting()
		{
			if (_nowPlayingId != null)
			{
				Track track = _queue.FirstOrDefault((Track t) => t.Id == _nowPlayingId) ?? _library.FirstOrDefault((Track t) => t.Id == _nowPlayingId);
				if (track != null)
				{
					UpdatePlayerBarColorAsync(track);
				}
			}
		}

		private static Color ParseHexColor(string hex)
		{
			hex = hex.TrimStart('#');
			return Color.FromArgb(byte.MaxValue, Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16));
		}

		public void RefreshThemeDependentUI()
		{
			_coverColorCache.Clear();
			if (_currentIndex >= 0)
			{
				UpdatePlayerBarColorAsync(_library[_currentIndex]);
			}
			else if (App.Settings.Current.Backdrop.IsSolidLike())
			{
				((Panel)PlayerBar).Background = (Brush)Application.Current.Resources["AppSurfaceBrush"];
			}
			ApplyCustomBackground();
			ApplyNativeWindowBackgroundFix();
			ForceUIRepaint();
		}

		// Boutons dont ForceUIRepaint a deja force BorderThickness (voir plus bas) : on ne les confond pas avec ceux
		// qui ont une bordure explicite dans le XAML.
		private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.UI.Xaml.Controls.Button, object> _borderForcedButtons = new();

		private void ForceUIRepaint()
		{
			ElementTheme currentTheme = ((FrameworkElement)RootGrid).RequestedTheme;
			ElementTheme flipped = (ElementTheme)(((int)currentTheme != 1) ? 1 : 2);
			((FrameworkElement)RootGrid).RequestedTheme = flipped;

			// Le simple toggle de RequestedTheme sur RootGrid ne suffit pas pour les brushes
			// ajoutees/mutees dynamiquement (ex: etats PointerOver des ToggleSwitch/CheckBox
			// coches en theme blanc pur) : chaque controle deja rendu garde son template deja
			// resolu tant qu'on ne le force pas individuellement a re-transitionner. On toggle
			// donc aussi RequestedTheme sur chaque controle interactif concerne, dans tout
			// l'arbre visuel de la fenetre (pas seulement la page actuellement affichee, car
			// SettingsPage reste en cache meme masquee).
			var allToggles = FindAllVisualChildren<Microsoft.UI.Xaml.Controls.ToggleSwitch>(RootGrid).ToList();
			var allChecks = FindAllVisualChildren<Microsoft.UI.Xaml.Controls.CheckBox>(RootGrid).ToList();
			var allRadios = FindAllVisualChildren<Microsoft.UI.Xaml.Controls.RadioButton>(RootGrid).ToList();
			var allButtons = FindAllVisualChildren<Microsoft.UI.Xaml.Controls.Button>(RootGrid).ToList();

			foreach (var toggle in allToggles) toggle.RequestedTheme = flipped;
			foreach (var check in allChecks) check.RequestedTheme = flipped;
			foreach (var radio in allRadios) radio.RequestedTheme = flipped;
			foreach (var btn in allButtons) btn.RequestedTheme = flipped;

			// Thickness (ex: ButtonBorderThemeThickness) n'est PAS un objet mutable-en-place
			// comme une SolidColorBrush : le toggle de RequestedTheme ci-dessus ne suffit pas
			// a la faire relire par les Button deja rendus. On la relit depuis les Resources
			// et on la reapplique explicitement a chaque bouton pour forcer la mise a jour de
			// sa bordure (visible/invisible) lors d'un changement depuis/vers le theme blanc pur.
			if (Application.Current.Resources.TryGetValue("ButtonBorderThemeThickness", out object thicknessObj) && thicknessObj is Microsoft.UI.Xaml.Thickness borderThickness)
			{
				foreach (var btn in allButtons)
				{
					// Un bouton dont le XAML fixe explicitement BorderThickness (ex. Aleatoire / Tri / sens du tri) garde sa bordure :
					// avant, cette boucle l'ecrasait avec la valeur du theme (0 hors theme blanc) pour tout bouton deja affiche,
					// donc les boutons de la Bibliotheque (page chargee au demarrage) perdaient leur bordure.
					// On ne touche donc qu'aux boutons SANS valeur locale, ou deja traites par cette methode.
					bool alreadyForced = _borderForcedButtons.TryGetValue(btn, out _);
					if (!alreadyForced && btn.ReadLocalValue(Microsoft.UI.Xaml.Controls.Control.BorderThicknessProperty) != DependencyProperty.UnsetValue)
					{
						continue;
					}
					btn.BorderThickness = borderThickness;
					if (!alreadyForced) _borderForcedButtons.Add(btn, new object());
				}
			}

			((Window)this).DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, (DispatcherQueueHandler)delegate
			{
				((FrameworkElement)RootGrid).RequestedTheme = currentTheme;
				foreach (var toggle in allToggles) toggle.RequestedTheme = currentTheme;
				foreach (var check in allChecks) check.RequestedTheme = currentTheme;
				foreach (var radio in allRadios) radio.RequestedTheme = currentTheme;
				foreach (var btn in allButtons) btn.RequestedTheme = currentTheme;
			});
		}

		private static System.Collections.Generic.IEnumerable<T> FindAllVisualChildren<T>(DependencyObject parent) where T : FrameworkElement
		{
			int count = VisualTreeHelper.GetChildrenCount(parent);
			for (int i = 0; i < count; i++)
			{
				var child = VisualTreeHelper.GetChild(parent, i);
				if (child is T typed)
				{
					yield return typed;
				}
				foreach (var descendant in FindAllVisualChildren<T>(child))
				{
					yield return descendant;
				}
			}
		}
	}
