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

	// Panneau "A suivre".
	public sealed partial class MainWindow
	{
		private void UpNextToggleBtn_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				UpNextToggleBtn.IsEnabled = false;
				UpNextToggleBtn.IsEnabled = true;
				VisualStateManager.GoToState(UpNextToggleBtn, "Normal", true);
				_isUpNextPanelOpen = !_isUpNextPanelOpen;
				if (_isUpNextPanelOpen)
				{
					if (_isMiniPlayerMode)
					{
						UpNextPanel.Width = double.NaN;
						UpNextPanel.HorizontalAlignment = HorizontalAlignment.Stretch;
						UpNextPanel.Height = double.NaN;
						UpNextPanel.VerticalAlignment = VerticalAlignment.Stretch;
						UpNextPanel.Margin = new Thickness(16, 60, 16, 80);
					}
					else
					{
						UpNextPanel.Width = 360;
						UpNextPanel.HorizontalAlignment = HorizontalAlignment.Right;
						UpNextPanel.Height = 500;
						UpNextPanel.VerticalAlignment = VerticalAlignment.Bottom;
						UpNextPanel.Margin = new Thickness(0, 0, 24, 90);
					}
					if (UpNextPanelBackgroundBorder != null)
					{
						if (_isMiniPlayerMode || _isNowPlayingModeActive)
						{
							Color bg = Darken(_lastComputedAvgColor, 0.4);
							UpNextPanelBackgroundBorder.Background = new SolidColorBrush(Color.FromArgb(255, bg.R, bg.G, bg.B));
							UpNextPanelBackgroundBorder.Opacity = 1.0;
							SetDarkOverrides(UpNextPanel, IsWhiteSolidTheme());
							UpNextPanel.RequestedTheme = ElementTheme.Dark;
						}
						else
						{
							UpNextPanelBackgroundBorder.Background = (Brush)Application.Current.Resources["AppSurfaceBrush"];
							UpNextPanelBackgroundBorder.Opacity = 0.95;
							SetDarkOverrides(UpNextPanel, false);
							UpNextPanel.RequestedTheme = ElementTheme.Default;
						}
					}
					((UIElement)UpNextOverlay).Visibility = Visibility.Visible;
					((UIElement)UpNextPanel).Visibility = Visibility.Visible;
					ForceRetheme(UpNextPanel, (_isMiniPlayerMode || _isNowPlayingModeActive) ? ElementTheme.Dark : ElementTheme.Default);
					UpdateUpNextPanel();
					DoubleAnimation val = new DoubleAnimation
					{
						From = 520.0,
						To = 0.0,
						Duration = TimeSpan.FromMilliseconds(400.0),
						EasingFunction = (EasingFunctionBase)new ExponentialEase
						{
							EasingMode = EasingMode.EaseOut,
							Exponent = 6.0
						}
					};
					Storyboard val2 = new Storyboard();
					val2.Children.Add((Timeline)(object)val);
					Storyboard.SetTarget((Timeline)(object)val, (DependencyObject)UpNextTransform);
					Storyboard.SetTargetProperty((Timeline)(object)val, "Y");
					val2.Begin();
				}
				else
				{
					((UIElement)UpNextOverlay).Visibility = Visibility.Collapsed;
					DoubleAnimation val3 = new DoubleAnimation
					{
						From = 0.0,
						To = 520.0,
						Duration = TimeSpan.FromMilliseconds(250.0),
						EasingFunction = (EasingFunctionBase)new ExponentialEase
						{
							EasingMode = EasingMode.EaseIn,
							Exponent = 4.0
						}
					};
					Storyboard val4 = new Storyboard();
					val4.Children.Add((Timeline)(object)val3);
					Storyboard.SetTarget((Timeline)(object)val3, (DependencyObject)UpNextTransform);
					Storyboard.SetTargetProperty((Timeline)(object)val3, "Y");
					((Timeline)val4).Completed += delegate
					{
						((UIElement)UpNextPanel).Visibility = Visibility.Collapsed;
					};
					val4.Begin();
				}
			}
			catch (Exception ex)
			{
				Debug.WriteLine(ex.ToString());
			}
		}

		private void UpNextOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
		{
			if (_isUpNextPanelOpen)
			{
				UpNextToggleBtn_Click(this, new RoutedEventArgs());
			}
		}

		private void UpdateUpNextPanel()
		{
			UpdateUpNextPanelLocal();
			if (_togetherActive) ApplyTogetherUpNext();
		}

		private void UpdateUpNextPanelLocal()
		{
			if (!_isUpNextPanelOpen || UpNextPanel == (Grid)null)
			{
				return;
			}
			Track track = ((_nowPlayingTrack != null && _nowPlayingTrack.Id == _nowPlayingId) ? _nowPlayingTrack : null) ?? _queue?.FirstOrDefault((Track t) => t.Id == _nowPlayingId) ?? _library.FirstOrDefault((Track t) => t.Id == _nowPlayingId) ?? _library.FirstOrDefault((Track t) => string.Equals(t.FilePath, _nowPlayingFilePath, StringComparison.OrdinalIgnoreCase));
			if (track != null)
			{
				UpNextCurrentTitle.Text = track.Title;
				UpNextCurrentArtist.Text = track.Artist;
				string value = (string.IsNullOrEmpty(track.Album) ? Strings.Current.CS_AlbumInconnu : track.Album);
				string value2 = ((track.Year > 0) ? $" \u2022 {track.Year}" : "");
				string value3 = (_isCurrentlyPlayingManualQueue ? Strings.Current.MainWindow_UpNext_ManualQueue : (_queueSourceName ?? Strings.Current.MainWindow_UpNext_FromLibrary));
				UpNextCurrentAlbum.Text = $"{value}{value2} \u2022 {track.DurationDisplay} \u2022 {value3}";
				((UIElement)UpNextCurrentSource).Visibility = Visibility.Collapsed;
				if (!string.IsNullOrEmpty(track.CoverArtPath))
				{
					ImageBrush val = new ImageBrush
					{
						Stretch = Stretch.UniformToFill
					};
					try
					{
						val.ImageSource = (ImageSource)new BitmapImage(new Uri(track.CoverArtPath)) { DecodePixelWidth = 120 };
						UpNextCurrentCoverBorder.Background = (Brush)val;
					}
					catch
					{
						UpNextCurrentCoverBorder.Background = null;
					}
				}
				else
				{
					UpNextCurrentCoverBorder.Background = null;
				}
			}
			if (_togetherActive) { return; }   // en session la liste (file commune + suite du Driver) est construite par ApplyTogetherUpNext
			_upNextDisplayList.Clear();
			if (_manualQueue.Count > 0)
			{
				_upNextDisplayList.AddRange(_manualQueue);
			}
			if (_playbackMode == PlaybackMode.Shuffle)
			{
				if (_playbackFuture != null && _playbackFuture.Count > 0)
				{
					_upNextDisplayList.AddRange(_playbackFuture);
				}
				if (_shuffleUpcoming.Count == 0 && _queue != null && _queue.Count > 1)
				{
					RegenerateShuffleUpcoming();
				}
				int count = Math.Max(0, 30 - _upNextDisplayList.Count);
				_upNextDisplayList.AddRange(_shuffleUpcoming.Take(count));
				UpNextHeader.Text = Strings.Current.MainWindow_UpNext_Header + (Strings.Current.IsFr ? " (aléatoire)" : " (shuffle)");
			}
			else
			{
				if (_queue != null && _queueIndex >= 0 && _queueIndex < _queue.Count - 1)
				{
					_upNextDisplayList.AddRange(_queue.Skip(_queueIndex + 1).Take(50));
				}
				UpNextHeader.Text = Strings.Current.MainWindow_UpNext_Header;
			}
			if (((ItemsControl)UpNextListView).ItemsSource == null)
			{
				((ItemsControl)UpNextListView).ItemsSource = _upNextObsList;
			}
			if (_upNextObsList.SequenceEqual(_upNextDisplayList))
			{
				return;
			}
			_upNextObsList.Clear();
			foreach (Track upNextDisplay in _upNextDisplayList)
			{
				_upNextObsList.Add(upNextDisplay);
			}
		}

		private void UpNextListView_ItemClick(object sender, ItemClickEventArgs e)
		{
			if (_togetherActive) { if (e.ClickedItem is Track tgTrack) TogetherUpNextClick(tgTrack); return; }
			UpNextItemClickLocal(sender, e);
		}

		private void UpNextItemClickLocal(object sender, ItemClickEventArgs e)
		{
			if (e.ClickedItem is Track track)
			{
				if (_manualQueue.Contains(track))
				{
					_manualQueue.Remove(track);
					PlayTrack(track, null, isGoingBack: false, isGoingForward: false, null, fromManualQueue: true);
					SaveManualQueue();
				}
				else
				{
					PlayTrack(track, _queue);
				}
			}
		}

		private void UpNextRemoveBtn_Click(object sender, RoutedEventArgs e)
		{
			if (_togetherActive) { if (sender is FrameworkElement { Tag: Track tgTrack }) TogetherRemove(tgTrack); return; }
			UpNextRemoveLocal(sender, e);
		}

		private void UpNextRemoveLocal(object sender, RoutedEventArgs e)
		{
			Button val = sender as Button;
			if (val == null || !(((FrameworkElement)val).Tag is Track item))
			{
				return;
			}
			if (_manualQueue.Remove(item))
			{
				_queuePageInstance?.SetQueue(_manualQueue);
				SaveManualQueue();
			}
			else if (_playbackMode == PlaybackMode.Shuffle)
			{
				_shuffleUpcoming.Remove(item);
				if (_queue != null)
				{
					int num = _queue.IndexOf(item);
					if (num >= 0)
					{
						_queue.RemoveAt(num);
						if (num <= _queueIndex)
						{
							_queueIndex = Math.Max(0, _queueIndex - 1);
						}
					}
				}
			}
			else if (_queue != null)
			{
				int num2 = _queue.IndexOf(item);
				if (num2 >= 0)
				{
					_queue.RemoveAt(num2);
					if (num2 <= _queueIndex)
					{
						_queueIndex = Math.Max(0, _queueIndex - 1);
					}
				}
			}
			UpdateUpNextPanel();
		}

		private void UpNextListView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
		{
			if (_togetherActive) { if (UpNextListView.ItemsSource is ObservableCollection<Track> tgList) TogetherReorder(tgList.ToList()); return; }
			UpNextDragCompletedLocal(sender, args);
		}

		private void UpNextDragCompletedLocal(ListViewBase sender, DragItemsCompletedEventArgs args)
		{
			if (!(((ItemsControl)UpNextListView).ItemsSource is ObservableCollection<Track> observableCollection))
			{
				return;
			}
			_manualQueue.Clear();
			List<Track> list = new List<Track>();
			foreach (Track item in observableCollection)
			{
				list.Add(item);
			}
			if (_playbackMode == PlaybackMode.Shuffle)
			{
				_shuffleUpcoming.Clear();
				_shuffleUpcoming.AddRange(list);
			}
			else if (_queue != null && _queueIndex >= 0)
			{
				List<Track> collection = _queue.Take(_queueIndex + 1).ToList();
				_queue.Clear();
				_queue.AddRange(collection);
				_queue.AddRange(list);
			}
			_queuePageInstance?.SetQueue(_manualQueue);
			SaveManualQueue();
		}
	}
