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

	// Navigation : barre laterale et ouverture des pages.
	public sealed partial class MainWindow
	{
		[Obsolete("Remplace par MainWindow.NavOrder.cs (ordre personnalise + animations)")]
		private void RefreshNavCategoriesLegacy()
		{
			AppSettings current = App.Settings.Current;
			List<NavigationViewItem> list = new List<NavigationViewItem> { NavLibrary, NavAlbums, NavPlaylists, NavQueue, NavArtists, NavGenres, NavFolders, NavStatistics, NavDownload };
			List<bool> list2 = new List<bool> { current.ShowLibraryCategory, current.ShowAlbumsCategory, current.ShowPlaylistsCategory, true, current.ShowArtistsCategory, current.ShowGenresCategory, current.ShowFoldersCategory, current.ShowStatisticsCategory, current.ShowDownloadCategory };
			for (int i = 0; i < list.Count; i++)
			{
				NavigationViewItem item = list[i];
				bool flag = list2[i];
				if (flag && !RootNav.MenuItems.Contains(item))
				{
					int index = 0;
					for (int j = 0; j < i; j++)
					{
						if (list2[j] && RootNav.MenuItems.Contains(list[j]))
						{
							index = RootNav.MenuItems.IndexOf(list[j]) + 1;
						}
					}
					RootNav.MenuItems.Insert(index, item);
					Storyboard val = new Storyboard();
					((UIElement)item).Opacity = 0.0;
					((UIElement)item).RenderTransform = (Transform)new TranslateTransform
					{
						X = -20.0
					};
					DoubleAnimation val2 = new DoubleAnimation
					{
						From = 0.0,
						To = 1.0,
						Duration = TimeSpan.FromMilliseconds(300.0)
					};
					Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)item);
					Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
					DoubleAnimation val3 = new DoubleAnimation
					{
						From = -20.0,
						To = 0.0,
						Duration = TimeSpan.FromMilliseconds(300.0),
						EasingFunction = (EasingFunctionBase)new CubicEase
						{
							EasingMode = EasingMode.EaseOut
						}
					};
					Storyboard.SetTarget((Timeline)(object)val3, (DependencyObject)((UIElement)item).RenderTransform);
					Storyboard.SetTargetProperty((Timeline)(object)val3, "X");
					val.Children.Add((Timeline)(object)val2);
					val.Children.Add((Timeline)(object)val3);
					val.Begin();
				}
				else
				{
					if (flag || !RootNav.MenuItems.Contains(item))
					{
						continue;
					}
					Storyboard val4 = new Storyboard();
					if (!(((UIElement)item).RenderTransform is TranslateTransform))
					{
						((UIElement)item).RenderTransform = (Transform)new TranslateTransform();
					}
					DoubleAnimation val5 = new DoubleAnimation
					{
						From = ((UIElement)item).Opacity,
						To = 0.0,
						Duration = TimeSpan.FromMilliseconds(200.0)
					};
					Storyboard.SetTarget((Timeline)(object)val5, (DependencyObject)item);
					Storyboard.SetTargetProperty((Timeline)(object)val5, "Opacity");
					DoubleAnimation val6 = new DoubleAnimation
					{
						From = 0.0,
						To = -20.0,
						Duration = TimeSpan.FromMilliseconds(200.0)
					};
					Storyboard.SetTarget((Timeline)(object)val6, (DependencyObject)((UIElement)item).RenderTransform);
					Storyboard.SetTargetProperty((Timeline)(object)val6, "X");
					val4.Children.Add((Timeline)(object)val5);
					val4.Children.Add((Timeline)(object)val6);
					((Timeline)val4).Completed += delegate
					{
						if (RootNav.MenuItems.Contains(item))
						{
							RootNav.MenuItems.Remove(item);
						}
						((UIElement)item).RenderTransform = null;
					};
					val4.Begin();
				}
			}
		}

		public void NavigateToArtist(string artist)
		{
			List<Track> list = _library.Where((Track t) => string.Equals(t.Artist, artist, StringComparison.OrdinalIgnoreCase)).ToList();
			if (list.Count > 0)
			{
				if (RootNav.SelectedItem != null)
			{
				_lastNavSelectedItem = RootNav.SelectedItem;
			}
			RootNav.SelectionChanged -= RootNav_SelectionChanged;
			if (RootNav.SelectedItem is NavigationViewItem selNvi) 
			{ 
				selNvi.IsSelected = false; 
				VisualStateManager.GoToState(selNvi, "Normal", false);
				VisualStateManager.GoToState(selNvi, "Unselected", false);
			}
			if (RootNav.SettingsItem is NavigationViewItem settingsNvi) 
			{ 
				settingsNvi.IsSelected = false; 
				VisualStateManager.GoToState(settingsNvi, "Normal", false);
				VisualStateManager.GoToState(settingsNvi, "Unselected", false);
			}
			foreach (var objItem in RootNav.MenuItems) { if (objItem is NavigationViewItem nItem) nItem.IsSelected = false; }
			RootNav.SelectedItem = RootNav.MenuItems[0];
			RootNav.SelectedItem = DummyEndItem;
			RootNav.IsSettingsVisible = false;
			RootNav.IsSettingsVisible = true;
			RootNav.SelectionChanged += RootNav_SelectionChanged;
				ShowTrackCollection(artist, list, Strings.Current.CS_Artiste);
			}
		}

		public void NavigateToAlbum(string album)
		{
			List<Track> list = _library.Where((Track t) => string.Equals(t.Album, album, StringComparison.OrdinalIgnoreCase)).ToList();
			if (list.Count > 0)
			{
				if (RootNav.SelectedItem != null)
			{
				_lastNavSelectedItem = RootNav.SelectedItem;
			}
			RootNav.SelectionChanged -= RootNav_SelectionChanged;
			if (RootNav.SelectedItem is NavigationViewItem selNvi) 
			{ 
				selNvi.IsSelected = false; 
				VisualStateManager.GoToState(selNvi, "Normal", false);
				VisualStateManager.GoToState(selNvi, "Unselected", false);
			}
			if (RootNav.SettingsItem is NavigationViewItem settingsNvi) 
			{ 
				settingsNvi.IsSelected = false; 
				VisualStateManager.GoToState(settingsNvi, "Normal", false);
				VisualStateManager.GoToState(settingsNvi, "Unselected", false);
			}
			foreach (var objItem in RootNav.MenuItems) { if (objItem is NavigationViewItem nItem) nItem.IsSelected = false; }
			RootNav.SelectedItem = RootNav.MenuItems[0];
			RootNav.SelectedItem = DummyEndItem;
			RootNav.IsSettingsVisible = false;
			RootNav.IsSettingsVisible = true;
			RootNav.SelectionChanged += RootNav_SelectionChanged;
				ShowTrackCollection(album, list, Strings.Current.CS_Album);
			}
		}

		private void NowPlayingArtist_Click(object sender, RoutedEventArgs e)
		{
			if (((ContentControl)NowPlayingArtist).Content is string text && !string.IsNullOrWhiteSpace(text))
			{
				NavigateToArtist(text);
			}
		}

		private void NowPlayingAlbum_Click(object sender, RoutedEventArgs e)
		{
			if (((ContentControl)NowPlayingAlbum).Content is string text && !string.IsNullOrWhiteSpace(text))
			{
				NavigateToAlbum(text);
			}
		}

		public void NavigateToPlaylistDetail(Playlist playlist, List<Track> librarySnapshot)
		{
			ContentFrame.Navigate(typeof(PlaylistDetailPage), (object)new Tuple<Playlist, List<Track>>(playlist, librarySnapshot), (NavigationTransitionInfo)new SuppressNavigationTransitionInfo());
			((Window)this).DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, (DispatcherQueueHandler)delegate
			{
				if (((ContentControl)ContentFrame).Content is PlaylistDetailPage playlistDetailPage)
				{
					playlistDetailPage.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
				}
			});
		}

		public async void ShowTrackCollection(string title, List<Track> tracks, string? subtitle = null)
		{
			if (((ContentControl)ContentFrame).Content != null && (int)((UIElement)ContentFrame).Visibility == 0)
			{
				await AnimationHelper.PlayExitAnimationAsync((UIElement)ContentFrame, -20f);
			}
			if ((Page)_libraryPageInstance == (Page)null)
			{
				_libraryPageInstance = new LibraryPage();
			}
			_libraryPageInstance.ShowCollection(title, subtitle, tracks);
			((ContentControl)ContentFrame).Content = _libraryPageInstance;
			AnimationHelper.PlayEntranceAnimation((UIElement)ContentFrame);
		}

		private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
		{
			if (args.SelectedItem == DummyEndItem || args.SelectedItem == null) return;
			NavigationViewItemBase selectedItemContainer = args.SelectedItemContainer;
			string tag = ((selectedItemContainer == (NavigationViewItemBase)null) ? null : ((FrameworkElement)selectedItemContainer).Tag?.ToString()) ?? "";
			NavigateToSidebarItem(tag, args.IsSettingsSelected);
		}

		private async void NavigateToSidebarItem(string? tag, bool isSettings, object? parameter = null)
		{
			_pendingNavTag = tag;
			_pendingNavIsSettings = isSettings;
			_pendingNavParameter = parameter;
			if (_isNavigating)
			{
				return;
			}
			_isNavigating = true;
			try
			{
				while (true)
				{
					string currentTag = _pendingNavTag;
					bool currentSettings = _pendingNavIsSettings;
					object currentParameter = _pendingNavParameter;
					if ((int)((UIElement)ContentFrame).Visibility == 0 && ((ContentControl)ContentFrame).Content != null)
					{
						await AnimationHelper.PlayExitAnimationAsync((UIElement)ContentFrame, -20f);
					}
					else if ((int)((UIElement)SettingsContainer).Visibility == 0)
					{
						await AnimationHelper.PlayExitAnimationAsync((UIElement)SettingsContainer, -20f);
					}
					if (_pendingNavTag != currentTag || _pendingNavIsSettings != currentSettings)
					{
						continue;
					}
					SetNowPlayingMode(isActive: false, null);
                    if (currentSettings)
                    {
						((UIElement)ContentFrame).Visibility = Visibility.Collapsed;
						((UIElement)SettingsContainer).Visibility = Visibility.Visible;
						AnimationHelper.PlayEntranceAnimation((UIElement)SettingsContainer);
					}
					else
					{
						((UIElement)SettingsContainer).Visibility = Visibility.Collapsed;
						((UIElement)ContentFrame).Visibility = Visibility.Visible;
						ContentFrame.BackStack.Clear();
						if (!string.IsNullOrEmpty(currentTag))
						{
							switch (currentTag)
							{
							case "library":
								((ContentControl)ContentFrame).Content = _libraryPageInstance;
								_libraryPageInstance?.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								if ((Page)_libraryPageInstance != (Page)null)
								{
									_libraryPageInstance.ResetToLibrary(_library);
								}
								break;
							case "albums":
								if ((Page)_albumsPageInstance == (Page)null)
								{
									_albumsPageInstance = new AlbumsPage();
								}
								((ContentControl)ContentFrame).Content = _albumsPageInstance;
								_albumsPageInstance.LoadData(_library);
								_albumsPageInstance.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								if (currentParameter is string albumName)
								{
									_albumsPageInstance.SetSearch(albumName);
								}
								break;
							case "playlists":
								if ((Page)_playlistsPageInstance == (Page)null)
								{
									_playlistsPageInstance = new PlaylistsPage();
								}
								((ContentControl)ContentFrame).Content = _playlistsPageInstance;
								_playlistsPageInstance.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								_playlistsPageInstance.RefreshAsync();
								break;
							case "artists":
								if ((Page)_artistsPageInstance == (Page)null)
								{
									_artistsPageInstance = new ArtistsPage();
								}
								((ContentControl)ContentFrame).Content = _artistsPageInstance;
								_artistsPageInstance.LoadData(_library);
								_artistsPageInstance.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								if (currentParameter is string artistName)
								{
									_artistsPageInstance.SetSearch(artistName);
								}
								break;
							case "genres":
								if ((Page)_genresPageInstance == (Page)null)
								{
									_genresPageInstance = new GenresPage();
								}
								((ContentControl)ContentFrame).Content = _genresPageInstance;
								_genresPageInstance.LoadData(_library);
								_genresPageInstance.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								break;
							case "folders":
								if ((Page)_foldersPageInstance == (Page)null)
								{
									_foldersPageInstance = new FoldersPage();
								}
								((ContentControl)ContentFrame).Content = _foldersPageInstance;
								_foldersPageInstance.LoadData(_library);
								_foldersPageInstance.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								break;
							case "statistics":
								if ((Page)_statisticsPageInstance == (Page)null)
								{
									_statisticsPageInstance = new StatisticsPage();
								}
								((ContentControl)ContentFrame).Content = _statisticsPageInstance;
								_statisticsPageInstance.LoadData(_library);
								break;
							case "queue":
								if ((Page)_queuePageInstance == (Page)null)
								{
									_queuePageInstance = new QueuePage();
								}
								((ContentControl)ContentFrame).Content = _queuePageInstance;
								_queuePageInstance.SetQueue(_manualQueue);
								_queuePageInstance.SetNowPlayingId(_nowPlayingId, _nowPlayingFilePath);
								break;
							case "download":
								if ((Page)_downloadPageInstance == (Page)null)
								{
									_downloadPageInstance = new DownloadPage();
								}
								((ContentControl)ContentFrame).Content = _downloadPageInstance;
								break;
							case "listen":
								if (_listenPageInstance == null)
								{
									_listenPageInstance = new ListenPage();
								}
								((ContentControl)ContentFrame).Content = _listenPageInstance;
								ClearListenUnseen();   // on est sur la page À deux : la pastille de notification disparait
								break;
							}
						}
						AnimationHelper.PlayEntranceAnimation((UIElement)ContentFrame);
					}
					if (!(_pendingNavTag == currentTag) || _pendingNavIsSettings != currentSettings)
					{
						continue;
					}
					break;
				}
			}
			finally
			{
				_isNavigating = false;
			}
		}

		public void RestoreSidebarSelection()
		{
			object obj = (RootNav.SelectedItem == null || RootNav.SelectedItem == DummyEndItem) ? _lastNavSelectedItem : RootNav.SelectedItem;
			NavigationViewItem val = obj as NavigationViewItem;
			if (val != (NavigationViewItem)null)
			{
				object settingsItem = RootNav.SettingsItem;
				bool isSettings = (settingsItem as NavigationViewItem) == val;
				RootNav.SelectedItem = val;
				val.IsSelected = true;
				NavigateToSidebarItem(((FrameworkElement)val).Tag?.ToString(), isSettings);
			}
		}

		private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
		{
			Microsoft.UI.Input.PointerPointProperties properties = e.GetCurrentPoint((UIElement)RootGrid).Properties;
			LastClickWasXButton = (int)properties.PointerUpdateKind == 7 || properties.IsXButton1Pressed;
			if (LastClickWasXButton)
			{
				if ((!(((ContentControl)ContentFrame).Content is PlaylistsPage playlistsPage) || !playlistsPage.TryGoBack()) && (!(((ContentControl)ContentFrame).Content is LibraryPage libraryPage) || !libraryPage.TryGoBack()))
				{
					if (((ContentControl)ContentFrame).Content is PlaylistDetailPage)
					{
						RestoreSidebarSelection();
					}
					else if (ContentFrame.CanGoBack)
					{
						ContentFrame.GoBack();
					}
				}
				e.Handled = true;
			}
			else if (properties.IsXButton2Pressed && ContentFrame.CanGoForward)
			{
				ContentFrame.GoForward();
				e.Handled = true;
			}
			HideInfoOverlay();
		}

		private void RootGrid_PointerReleased(object sender, PointerRoutedEventArgs e)
		{
		}
	}
