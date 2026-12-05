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

	// Mini lecteur et zone de notification.
	public sealed partial class MainWindow
	{
		private void ShowMiniPlayer_Click(object sender, RoutedEventArgs e)
		{
			ShowMiniPlayer();
		}

		public void ShowMiniPlayer()
		{
			if (!_isMiniPlayerMode)
			{
				_isMiniPlayerMode = true;
				UpdateHalloweenDecorations();
				UpdateChristmasDecorations();
				_savedMainWindowWidth = ((Window)this).AppWindow.Size.Width;
				_savedMainWindowHeight = ((Window)this).AppWindow.Size.Height;
				_savedMainWindowX = ((Window)this).AppWindow.Position.X;
				_savedMainWindowY = ((Window)this).AppWindow.Position.Y;
				((UIElement)AppTitleBar).Visibility = Visibility.Collapsed;
				((UIElement)RootNav).Visibility = Visibility.Collapsed;
				((UIElement)PlayerBar).Visibility = Visibility.Collapsed;
				((UIElement)MiniPlayerGrid).Visibility = Visibility.Visible;
				RefreshOverlayTheme(MiniPlayerGrid);
				AppWindowPresenter presenter = ((Window)this).AppWindow.Presenter;
				OverlappedPresenter val = presenter as OverlappedPresenter;
				if (val != null)
				{
					val.SetBorderAndTitleBar(true, false);
					val.IsResizable = true;
					val.IsAlwaysOnTop = App.Settings.Current.MiniPlayerAlwaysOnTop;
				}
				DisplayArea fromWindowId = DisplayArea.GetFromWindowId(((Window)this).AppWindow.Id, DisplayAreaFallback.Nearest);
				RectInt32 workArea = fromWindowId.WorkArea;
				int num = 340;
				int num2 = 600;
				// Taille memorisee a la derniere sortie du mini lecteur (bornee a la zone de travail de l'ecran).
				if (App.Settings.Current.MiniPlayerWidth >= 200 && App.Settings.Current.MiniPlayerHeight >= 250)
				{
					num = Math.Min(App.Settings.Current.MiniPlayerWidth, workArea.Width);
					num2 = Math.Min(App.Settings.Current.MiniPlayerHeight, workArea.Height);
				}
				int num3 = workArea.X + workArea.Width - num - 24;
				int num4 = workArea.Y + workArea.Height - num2 - 24;
				((Window)this).AppWindow.MoveAndResize(new RectInt32(num3, num4, num, num2));
				// Re-enregistre la zone de drag pour la nouvelle geometrie de fenetre : la zone
				// declaree sur AppTitleBar correspond a la fenetre principale (pleine largeur, en
				// haut) et devient incoherente une fois la fenetre redimensionnee/repositionnee en
				// mini-lecteur, ce qui provoquait un saut au premier glisser-deposer.
				try
				{
					((Window)this).SetTitleBar((UIElement)MiniPlayerDragHandle);
				}
				catch { }
				UpdateMiniPlayerUI();
				// Reapplique les couleurs liees a la cover (paroles, boutons...) a chaque entree en mode mini :
				// entre-temps l'affichage normal a remis les paroles en couleur d'accent.
				UpdatePlayerButtonsColor();
				// Dynamic lyrics sizing based on mini player window height
				((FrameworkElement)MiniPlayerGrid).SizeChanged += MiniPlayerGrid_SizeChanged;
				UpdateMiniLyricsSize();
			}
		}
		
		private void MiniPlayerGrid_SizeChanged(object sender, SizeChangedEventArgs e)
		{
			UpdateMiniLyricsSize();
			ScheduleMiniSizeSave();
		}

		// Enregistre la taille du mini lecteur peu apres chaque redimensionnement : ainsi elle est memorisee
		// meme si l'app est fermee sans repasser par l'affichage normal.
		private DispatcherQueueTimer? _miniSizeSaveTimer;
		private void ScheduleMiniSizeSave()
		{
			if (!_isMiniPlayerMode) return;
			if (_miniSizeSaveTimer == null)
			{
				_miniSizeSaveTimer = ((Window)this).DispatcherQueue.CreateTimer();
				_miniSizeSaveTimer.Interval = TimeSpan.FromMilliseconds(600);
				_miniSizeSaveTimer.IsRepeating = false;
				_miniSizeSaveTimer.Tick += (_, _) => { if (_isMiniPlayerMode) SaveMiniPlayerSize(); };
			}
			_miniSizeSaveTimer.Stop();
			_miniSizeSaveTimer.Start();
		}
		
		private void UpdateMiniLyricsSize()
		{
			double h = ((FrameworkElement)MiniPlayerGrid).ActualHeight;
			if (h <= 0) h = 600;
			// Scale from 12 at 400px to 22 at 900px
			double scale = Math.Clamp((h - 400) / 500.0, 0.0, 1.0);
			double currentSize = 12 + scale * 10;
			double otherSize = 9 + scale * 6;
			double maxW = 240 + scale * 200;
			if (_lyricsLineCurrent != null) { _lyricsLineCurrent.FontSize = currentSize; _lyricsLineCurrent.MaxWidth = maxW; }
			if (_lyricsLinePrev != null) { _lyricsLinePrev.FontSize = otherSize; _lyricsLinePrev.MaxWidth = maxW; }
			if (_lyricsLineNext != null) { _lyricsLineNext.FontSize = otherSize; _lyricsLineNext.MaxWidth = maxW; }
		}

		private void SaveMiniPlayerSize(bool sync = false)
		{
			var size = ((Window)this).AppWindow.Size;
			if (size.Width < 200 || size.Height < 250) return;
			if (!sync && App.Settings.Current.MiniPlayerWidth == size.Width && App.Settings.Current.MiniPlayerHeight == size.Height) return;
			App.Settings.Current.MiniPlayerWidth = size.Width;
			App.Settings.Current.MiniPlayerHeight = size.Height;
			if (sync) App.Settings.SaveSync();
			else App.Settings.SaveAsync();
		}

		public async void RestoreMainWindow()
		{
			if (!_isMiniPlayerMode)
			{
				((Window)this).AppWindow.Show();
				return;
			}
			// Memorise la taille du mini lecteur avant de revenir a la fenetre principale.
			SaveMiniPlayerSize();
			_isMiniPlayerMode = false;
			UpdateHalloweenDecorations();
			UpdateChristmasDecorations();
			// Fenetre "cloaked" (invisible mais toujours rendue) pendant toute la transition : on ne
			// la revele qu'une fois la frame finale (taille normale) rendue -> plus de frame du mini.
			SetWindowCloak(true);
			UpdatePlayerButtonsColor();
			((UIElement)RootGrid).Opacity = 0.0;
			((UIElement)MiniPlayerGrid).Visibility = Visibility.Collapsed;
			((UIElement)AppTitleBar).Visibility = Visibility.Visible;
			((UIElement)RootNav).Visibility = Visibility.Visible;
			bool togetherBarPending = false;
			if (App.AudioEngine.CurrentTrack != null)
			{
				((UIElement)PlayerBar).Visibility = Visibility.Visible;
				RefreshOverlayTheme(PlayerBar);
			}
			else if (_togetherActive && _nowPlayingTrack != null)
			{
				if (PlayerBar.Opacity >= 1.0)
				{
					// La barre etait deja apparue avant le mini lecteur : reaffichage direct, sans animation.
					((UIElement)PlayerBar).Visibility = Visibility.Visible;
					RefreshOverlayTheme(PlayerBar);
				}
				else togetherBarPending = true;   // jamais affichee avant (premier son recu pendant le mini lecteur) : on garde l'animation d'apparition
			}
			await Task.Delay(30);
			AppWindowPresenter presenter = ((Window)this).AppWindow.Presenter;
			OverlappedPresenter val = presenter as OverlappedPresenter;
			if (val != null)
			{
				val.SetBorderAndTitleBar(true, true);
				val.IsAlwaysOnTop = false;
			}
			((Window)this).AppWindow.MoveAndResize(new RectInt32(_savedMainWindowX, _savedMainWindowY, _savedMainWindowWidth, _savedMainWindowHeight));
			try
			{
				((Window)this).SetTitleBar((UIElement)AppTitleBar);
			}
			catch { }
			await Task.Delay(30);
			UpdateGradientOverflowLayout();
			((FrameworkElement)MiniPlayerGrid).SizeChanged -= MiniPlayerGrid_SizeChanged;
			// Libere les pochettes du mini lecteur (rechargees a la prochaine entree en mode mini).
			MiniPlayerBackground.Background = null;
			if (MiniCoverImage != (Image)null) MiniCoverImage.Source = null;
			_miniCoverBitmap = null;
			_miniCoverPath = null;
			if (_lyricsLineCurrent != null) { _lyricsLineCurrent.FontSize = 28; _lyricsLineCurrent.MaxWidth = 540; }
			if (_lyricsLinePrev != null) { _lyricsLinePrev.FontSize = 22; _lyricsLinePrev.MaxWidth = 540; }
			if (_lyricsLineNext != null) { _lyricsLineNext.FontSize = 22; _lyricsLineNext.MaxWidth = 540; }
			((Window)this).AppWindow.Show();
			((UIElement)RootGrid).Opacity = 1.0;
			await WaitForRenderedFrameAsync(150);
			await WaitForRenderedFrameAsync(150);
			SetWindowCloak(false);
			if (togetherBarPending && _togetherActive && !_isMiniPlayerMode) ShowPlayerBar();
		}

		private void SetWindowCloak(bool cloak)
		{
			try
			{
				nint hwnd = WindowNative.GetWindowHandle((object)this);
				int value = cloak ? 1 : 0;
				DwmSetWindowAttribute(hwnd, 13, ref value, sizeof(int)); // DWMWA_CLOAK
			}
			catch { }
		}

		// Attend le prochain rendu XAML (avec timeout de securite).
		private static Task WaitForRenderedFrameAsync(int timeoutMs)
		{
			var tcs = new TaskCompletionSource();
			EventHandler<Microsoft.UI.Xaml.Media.RenderedEventArgs>? handler = null;
			handler = (s, e) =>
			{
				Microsoft.UI.Xaml.Media.CompositionTarget.Rendered -= handler;
				tcs.TrySetResult();
			};
			Microsoft.UI.Xaml.Media.CompositionTarget.Rendered += handler;
			return Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)).ContinueWith(_ =>
			{
				Microsoft.UI.Xaml.Media.CompositionTarget.Rendered -= handler;
			}, TaskScheduler.FromCurrentSynchronizationContext());
		}

		private void RestoreMainWindow_Click(object sender, RoutedEventArgs e)
		{
			RestoreMainWindow();
		}

		private void TrayToggle_Click(object sender, RoutedEventArgs e)
		{
			if (((Window)this).AppWindow.IsVisible && !_isMiniPlayerMode)
			{
				((Window)this).AppWindow.Hide();
			}
			else
			{
				RestoreMainWindow();
			}
		}

		private void TrayExit_Click(object sender, RoutedEventArgs e)
		{
			if (_isMiniPlayerMode) SaveMiniPlayerSize(sync: true);
			Application.Current.Exit();
		}

		private void TrayIcon_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
		{
			RestoreMainWindow();
		}

		private void UpdateMiniPlayerUI(Track track = null)
		{
			if (!_isMiniPlayerMode)
			{
				return;
			}
			if (track == null)
			{
				// En session "Ecoute a deux" le moteur local est en pause (voire n'a jamais joue) : le son affiche est celui du lecteur partage.
				track = (_togetherActive && _nowPlayingTrack != null) ? _nowPlayingTrack : App.AudioEngine.CurrentTrack;
			}
			UpdateRepeatButtonVisual();
			if (track != null)
			{
				FadeSwap(MiniTitle, track.Title, () => MiniTitle.Text = track.Title ?? "", 0, true, () => MiniTitle.Text);
				FadeSwap(MiniArtist, track.Artist, () => MiniArtist.Text = track.Artist ?? "", 45, true, () => MiniArtist.Text);
				if (!string.IsNullOrEmpty(track.CoverArtPath))
				{
					BitmapImage val = (_miniCoverBitmap != null && _miniCoverPath == track.CoverArtPath)
						? _miniCoverBitmap
						: new BitmapImage(new Uri(track.CoverArtPath)) { DecodePixelWidth = 720 };
					_miniCoverPath = track.CoverArtPath;
					_miniCoverBitmap = val;
					// Fondu enchaine de l'image de fond et de la cover du mini lecteur (cle = chemin de la cover affichee)
					string miniCoverKey = val.UriSource?.LocalPath ?? track.CoverArtPath;
					FadeSwap(MiniPlayerBackground, miniCoverKey, () => MiniPlayerBackground.Background = new ImageBrush
					{
						ImageSource = (ImageSource)val,
						Stretch = Stretch.UniformToFill
					}, 0, false, () => ((MiniPlayerBackground.Background as ImageBrush)?.ImageSource as BitmapImage)?.UriSource?.LocalPath);
					if (MiniCoverImage != (Image)null)
					{
						FadeSwap(MiniCoverImage, miniCoverKey, () => MiniCoverImage.Source = (ImageSource)val, 0, false, () => (MiniCoverImage.Source as BitmapImage)?.UriSource?.LocalPath);
					}
				}
				else
				{
					MiniPlayerBackground.Background = null;
					if (MiniCoverImage != (Image)null)
					{
						MiniCoverImage.Source = null;
					}
				}
				if (MiniPlayerColorTint != (Border)null)
				{
					if (_gradientStartColor.HasValue)
					{
						TweenBorderBackground(MiniPlayerColorTint, _gradientStartColor.Value);
					}
					else
					{
						MiniPlayerColorTint.Background = (Brush)new SolidColorBrush(Color.FromArgb(byte.MaxValue, (byte)30, (byte)30, (byte)30));
					}
				}
			}
			else
			{
				MiniTitle.Text = "";
				MiniArtist.Text = "";
				MiniPlayerBackground.Background = null;
				if (MiniCoverImage != (Image)null)
				{
					MiniCoverImage.Source = null;
				}
			}
		}
	}
