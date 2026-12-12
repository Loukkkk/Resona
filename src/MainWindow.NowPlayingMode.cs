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

	// Mode "en cours de lecture" : grande pochette, fond flou, animations de changement de son.
	public sealed partial class MainWindow
	{
		private void RefreshPlayerBarForNowPlaying()
		{
			if (_playerBarIdleBackground == null) return;
			((Panel)PlayerBar).Background = _isNowPlayingModeActive
				? (Brush)new SolidColorBrush(Color.FromArgb(0, 0, 0, 0))
				: _playerBarIdleBackground;
		}

		public void SetNowPlayingMode(bool isActive, string? trackId)
		{
			bool isNowPlayingModeActive = _isNowPlayingModeActive;
			_isNowPlayingModeActive = isActive;
			RefreshPlayerBarForNowPlaying();
			if (isActive)
			{
				// Une sortie encore en cours (ou terminee mais "holdee") ne doit pas survivre a une entree.
				if (_npExitStoryboard != null)
				{
					_npExitStoryboard.Stop();
					_npExitStoryboard = null;
				}
				Track track = _library.FirstOrDefault((Track t) => t.Id == trackId) ?? _queue.FirstOrDefault((Track t) => t.Id == trackId);
				if (track != null)
				{
					UpdateNowPlayingBackground(track.CoverArtPath);
				}
				if (isNowPlayingModeActive)
				{
					UpdatePlayerButtonsColor();
					return;
				}
				// Vraie entree dans le mode : la cover repart a sa taille normale (le zoom du survol precedent etait encore "tenu").
				SetNowPlayingCenterCoverScale(1f, animate: false);
				((UIElement)NowPlayingBlurredBackground).Visibility = Visibility.Visible;
				((UIElement)NowPlayingDimOverlay).Visibility = Visibility.Visible;
				((UIElement)NowPlayingCenterCoverBorder).IsHitTestVisible = true;
				((UIElement)PlayerGradientFadeLayer).Opacity = 1.0;
				((UIElement)PlayerGradientColorLayer).Opacity = 1.0;
				((UIElement)PlayerGradientOverflow).Opacity = 0.0;
				Storyboard val = new Storyboard();
				DoubleAnimation val2 = new DoubleAnimation
				{
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(400.0)
				};
				Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)NowPlayingBlurredBackground);
				Storyboard.SetTargetProperty((Timeline)(object)val2, "Opacity");
				val.Children.Add((Timeline)(object)val2);
				DoubleAnimation val3 = new DoubleAnimation
				{
					To = 0.6,
					Duration = TimeSpan.FromMilliseconds(400.0)
				};
				Storyboard.SetTarget((Timeline)(object)val3, (DependencyObject)NowPlayingDimOverlay);
				Storyboard.SetTargetProperty((Timeline)(object)val3, "Opacity");
				val.Children.Add((Timeline)(object)val3);
				DoubleAnimation val4 = new DoubleAnimation
				{
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(400.0)
				};
				Storyboard.SetTarget((Timeline)(object)val4, (DependencyObject)NowPlayingCenterCoverBorder);
				Storyboard.SetTargetProperty((Timeline)(object)val4, "Opacity");
				val.Children.Add((Timeline)(object)val4);
				NowPlayingCenterCoverTransform.TranslateX = 0.0;
				DoubleAnimation val5 = new DoubleAnimation
				{
					To = -5.0,
					Duration = TimeSpan.FromMilliseconds(400.0)
				};
				Storyboard.SetTarget((Timeline)(object)val5, (DependencyObject)NowPlayingCenterCoverTransform);
				Storyboard.SetTargetProperty((Timeline)(object)val5, "TranslateY");
				val.Children.Add((Timeline)(object)val5);
				DoubleAnimation val6 = new DoubleAnimation
				{
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(150.0)
				};
				Storyboard.SetTarget((Timeline)(object)val6, (DependencyObject)NowPlayingCoverBorder);
				Storyboard.SetTargetProperty((Timeline)(object)val6, "Opacity");
				val.Children.Add((Timeline)(object)val6);
				DoubleAnimation val7 = new DoubleAnimation
				{
					To = 20.0,
					Duration = TimeSpan.FromMilliseconds(200.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseOut
					}
				};
				Storyboard.SetTarget((Timeline)(object)val7, (DependencyObject)NowPlayingCoverTransform);
				Storyboard.SetTargetProperty((Timeline)(object)val7, "Y");
				val.Children.Add((Timeline)(object)val7);
				// (le decalage du texte est gere par AddPlayerCoverCollapseAnimations)
				AddPlayerCoverCollapseAnimations(val, collapse: true, TimeSpan.Zero, TimeSpan.FromMilliseconds(250.0));
				UpdateNowPlayingTextMaxWidth();
				val.Begin();
				if (trackId != null && trackId == _nowPlayingId)
				{
					UpdatePlayerButtonsColor();
				}
			}
			else
			{
				// Deja hors mode grosse cover : ne pas relancer la storyboard de sortie (elle remettait
				// le gradient a sa valeur locale 0 puis le refaisait apparaitre -> double apparition).
				if (!isNowPlayingModeActive)
				{
					UpdatePlayerButtonsColor();
					return;
				}
				Storyboard val9 = new Storyboard();
				// Le gradient (ZIndex -1) est sous le fond flou : on le remet a 1 tout de suite, il est revele
				// par le fondu du fond flou. Ne plus animer son opacite : en opacite partielle, la couche de
				// couleur et la couche de fade ne s'annulent plus et la limite haute du gradient apparait.
				((UIElement)PlayerGradientOverflow).Opacity = 1.0;
				DoubleAnimation val11 = new DoubleAnimation
				{
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(300.0)
				};
				Storyboard.SetTarget((Timeline)(object)val11, (DependencyObject)NowPlayingBlurredBackground);
				Storyboard.SetTargetProperty((Timeline)(object)val11, "Opacity");
				val9.Children.Add((Timeline)(object)val11);
				DoubleAnimation val12 = new DoubleAnimation
				{
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(300.0)
				};
				Storyboard.SetTarget((Timeline)(object)val12, (DependencyObject)NowPlayingDimOverlay);
				Storyboard.SetTargetProperty((Timeline)(object)val12, "Opacity");
				val9.Children.Add((Timeline)(object)val12);
				DoubleAnimation val13 = new DoubleAnimation
				{
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(150.0)
				};
				Storyboard.SetTarget((Timeline)(object)val13, (DependencyObject)NowPlayingCenterCoverBorder);
				Storyboard.SetTargetProperty((Timeline)(object)val13, "Opacity");
				val9.Children.Add((Timeline)(object)val13);
				DoubleAnimation val14 = new DoubleAnimation
				{
					To = -5.0,
					Duration = TimeSpan.FromMilliseconds(150.0)
				};
				Storyboard.SetTarget((Timeline)(object)val14, (DependencyObject)NowPlayingCenterCoverTransform);
				Storyboard.SetTargetProperty((Timeline)(object)val14, "TranslateY");
				val9.Children.Add((Timeline)(object)val14);
				((UIElement)NowPlayingCenterCoverBorder).IsHitTestVisible = false;
				DoubleAnimation val15 = new DoubleAnimation
				{
					To = 1.0,
					Duration = TimeSpan.FromMilliseconds(150.0),
					BeginTime = TimeSpan.FromMilliseconds(100.0)
				};
				Storyboard.SetTarget((Timeline)(object)val15, (DependencyObject)NowPlayingCoverBorder);
				Storyboard.SetTargetProperty((Timeline)(object)val15, "Opacity");
				val9.Children.Add((Timeline)(object)val15);
				DoubleAnimation val16 = new DoubleAnimation
				{
					To = 0.0,
					Duration = TimeSpan.FromMilliseconds(200.0),
					EasingFunction = (EasingFunctionBase)new CubicEase
					{
						EasingMode = EasingMode.EaseOut
					}
				};
				Storyboard.SetTarget((Timeline)(object)val16, (DependencyObject)NowPlayingCoverTransform);
				Storyboard.SetTargetProperty((Timeline)(object)val16, "Y");
				val9.Children.Add((Timeline)(object)val16);
				// (le decalage du texte est gere par AddPlayerCoverCollapseAnimations)
				AddPlayerCoverCollapseAnimations(val9, collapse: false, TimeSpan.FromMilliseconds(100.0), TimeSpan.FromMilliseconds(250.0));
				UpdateNowPlayingTextMaxWidth();
				((Timeline)val9).Completed += delegate
				{
					if (!(((ContentControl)ContentFrame).Content is NowPlayingPage))
					{
						((UIElement)NowPlayingBlurredBackground).Visibility = Visibility.Collapsed;
						((UIElement)NowPlayingDimOverlay).Visibility = Visibility.Collapsed;
						// Le flou est vide : on oublie la pochette "appliquee", sinon UpdateNowPlayingBackground la croit deja chargee
						// au prochain retour en mode grosse cover (meme son) et le fond reste uni.
						ResetOutgoingNowPlayingLayers();
						_npBgPath = null;
						_npBlurAppliedPath = null;
						_npBgToken++;
						NowPlayingBlurredBackground.Source = null;
					}
				};
				_npExitStoryboard = val9;
				val9.Begin();
			}
			UpdatePlayerButtonsColor();
		}

		public async void UpdateNowPlayingBackground(string? coverPath)
		{
			if (string.IsNullOrEmpty(coverPath))
			{
				_npBgPath = null;
				_npBlurAppliedPath = null;
				_npBgToken++;
				NowPlayingBlurredBackground.Source = null;
				NowPlayingCenterCoverImage.Source = null;
				((UIElement)NowPlayingCenterPlaceholder).Visibility = Visibility.Visible;
				if (_npBlurFadePending) { _npBlurFadePending = false; StartNowPlayingBlurFade(); }
				return;
			}
			// Deja applique (ou en cours) pour cette pochette : rien a refaire (evite un double calcul et un double decalage).
			if (string.Equals(coverPath, _npBgPath, StringComparison.OrdinalIgnoreCase) && NowPlayingCenterCoverImage.Source != null)
			{
				return;
			}
			StashPreviousNowPlayingImages();   // pour la transition de changement de son (cover sortante + ancien fond)
			_npBgPath = coverPath;
			int bgToken = ++_npBgToken;
			try
			{
				NowPlayingCenterCoverImage.Source = (ImageSource)CreateCenterCoverBitmap(coverPath);
				((UIElement)NowPlayingCenterPlaceholder).Visibility = Visibility.Collapsed;
				byte[] bytes = await Task.Run(delegate
				{
					lock (_npBlurCache)
					{
						if (_npBlurCache.TryGetValue(coverPath, out byte[]? hit)) return hit;
					}
					byte[] array = File.ReadAllBytes(coverPath);
					using MemoryStream stream = new MemoryStream(array);
					using System.Drawing.Image original = System.Drawing.Image.FromStream(stream);
					using System.Drawing.Bitmap image = new System.Drawing.Bitmap(original, new System.Drawing.Size(32, 32));
					System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(512, 512);
					using (System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap))
					{
						graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
						graphics.DrawImage(image, 0, 0, 512, 512);
					}
					using MemoryStream memoryStream = new MemoryStream();
					try
					{
						bitmap.Save(memoryStream, System.Drawing.Imaging.ImageFormat.Jpeg);
					}
					catch
					{
						return array;
					}
					byte[] blurred = memoryStream.ToArray();
					lock (_npBlurCache)
					{
						if (!_npBlurCache.ContainsKey(coverPath))
						{
							_npBlurCache[coverPath] = blurred;
							_npBlurCacheOrder.Enqueue(coverPath);
							while (_npBlurCacheOrder.Count > 12)
							{
								_npBlurCache.Remove(_npBlurCacheOrder.Dequeue());
							}
						}
					}
					return blurred;
				});
				if (bgToken != _npBgToken) return;   // un son plus recent a pris la place pendant le calcul
				InMemoryRandomAccessStream ras = new InMemoryRandomAccessStream();
				try
				{
					DataWriter dw = new DataWriter(ras.GetOutputStreamAt(0uL));
					try
					{
						dw.WriteBytes(bytes);
						await dw.StoreAsync();
						ras.Seek(0uL);
						BitmapImage bmp = new BitmapImage();
						await bmp.SetSourceAsync(ras);
						if (bgToken != _npBgToken) return;
						NowPlayingBlurredBackground.Source = (ImageSource)bmp;
						_npBlurAppliedPath = coverPath;
						// Le fondu du fond attendait ce flou : on le lance maintenant (sans montrer l'ancienne image en fondu).
						if (_npBlurFadePending)
						{
							_npBlurFadePending = false;
							StartNowPlayingBlurFade();
						}
					}
					finally
					{
						((IDisposable)dw)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)ras)?.Dispose();
				}
			}
			catch
			{
			}
		}

		// Grosse cover : 400 px logiques, soit environ 825 px reels a 200 % d'echelle avec le zoom du survol.
		private const int CenterCoverShortSide = 900;

		// On borne le PETIT cote (UniformToFill recadre l'autre) : en bornant la largeur, une pochette large (ex. 16:9)
		// etait decodee avec une hauteur trop faible puis agrandie, donc pixelisee. Jamais d'agrandissement au decodage.
		private static BitmapImage CreateCenterCoverBitmap(string path)
		{
			var bitmap = new BitmapImage();
			try
			{
				// Lecture des dimensions seulement : les pixels ne sont pas decodes ici.
				using var stream = File.OpenRead(path);
				using var image = System.Drawing.Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
				if (image.Width >= image.Height)
					bitmap.DecodePixelHeight = Math.Min(image.Height, CenterCoverShortSide);
				else
					bitmap.DecodePixelWidth = Math.Min(image.Width, CenterCoverShortSide);
			}
			catch
			{
				bitmap.DecodePixelWidth = CenterCoverShortSide;   // format non lu par GDI+ (ex. webp)
			}
			bitmap.UriSource = new Uri(path);
			return bitmap;
		}

		private void AnimateTrackChange(bool isGoingBack)
		{
			Storyboard val = new Storyboard();
			PlayTrackChangeTransition(isGoingBack);
			double x = (isGoingBack ? (-420) : 420);   // la nouvelle cover vient de la droite (ou de la gauche en revenant en arriere) et se pose au centre
			NowPlayingCenterCoverTransform.TranslateX = x;
			((UIElement)NowPlayingCenterCoverBorder).Opacity = 0.0;
			((UIElement)NowPlayingBlurredBackground).Opacity = 0.0;
			DoubleAnimation val2 = new DoubleAnimation
			{
				From = x,
				To = 0.0,
				Duration = TimeSpan.FromMilliseconds(550.0),
				EasingFunction = (EasingFunctionBase)new CubicEase
				{
					EasingMode = EasingMode.EaseOut
				}
			};
			Storyboard.SetTarget((Timeline)(object)val2, (DependencyObject)NowPlayingCenterCoverTransform);
			Storyboard.SetTargetProperty((Timeline)(object)val2, "TranslateX");
			DoubleAnimation val3 = new DoubleAnimation
			{
				From = 0.0,
				To = 1.0,
				Duration = TimeSpan.FromMilliseconds(160.0)
			};
			Storyboard.SetTarget((Timeline)(object)val3, (DependencyObject)NowPlayingCenterCoverBorder);
			Storyboard.SetTargetProperty((Timeline)(object)val3, "Opacity");
			val.Children.Add((Timeline)(object)val2);
			val.Children.Add((Timeline)(object)val3);
			val.Begin();

			// Fond flou : le fondu demarre des que le NOUVEAU flou est affiche. Avant, il demarrait tout de suite alors que
			// l'image n'etait remplacee qu'apres un calcul asynchrone : les couleurs arrivaient en retard sur le texte,
			// et l'ancienne image apparaissait un instant en fondu avant d'etre remplacee.
			if (string.IsNullOrEmpty(_npBgPath) || string.Equals(_npBlurAppliedPath, _npBgPath, StringComparison.OrdinalIgnoreCase))
			{
				_npBlurFadePending = false;
				StartNowPlayingBlurFade();
			}
			else
			{
				_npBlurFadePending = true;
				HideNowPlayingBlur();   // cache l'ancien flou (meme si un precedent fondu le "tient" a 1) jusqu'a ce que le nouveau soit pret
			}
		}

		// Si la page "grosse cover" est deja affichee, met a jour pochette + fond + animation IMMEDIATEMENT (au moment ou
		// les textes changent) au lieu d'attendre le bloc a priorite basse de PlayTrack, qui les faisait arriver en retard.
		// Renvoie vrai si c'est fait (le bloc a priorite basse ne les refait alors pas).
		private bool TryEarlyNowPlayingUpdate(Track track, bool isGoingBack)
		{
			if (!_isNowPlayingModeActive || _isMiniPlayerMode) return false;
			if (((ContentControl)ContentFrame).Content is not NowPlayingPage npPage) return false;
			if (App.Settings.Current.AutoOpenNowPlaying)
			{
				NavigateToNowPlaying(track, isGoingBack);
			}
			else
			{
				npPage.UpdateTrackInfo(track);
				// Sans "ouvrir automatiquement la grosse cover", seul UpdateTrackInfo etait appele : le fond et la cover changeaient
				// d'un coup (flick). On joue la meme animation de changement de son que dans l'autre cas.
				AnimateTrackChange(isGoingBack);
			}
			return true;
		}

		private void HideNowPlayingBlur()
		{
			Storyboard hide = new Storyboard();
			DoubleAnimation anim = new DoubleAnimation
			{
				To = 0.0,
				Duration = TimeSpan.FromMilliseconds(1.0)
			};
			Storyboard.SetTarget((Timeline)(object)anim, (DependencyObject)NowPlayingBlurredBackground);
			Storyboard.SetTargetProperty((Timeline)(object)anim, "Opacity");
			hide.Children.Add((Timeline)(object)anim);
			hide.Begin();
		}

		private void StartNowPlayingBlurFade()
		{
			StartOutgoingBlurFadeOut();   // l'ancien fond flou disparait sous le nouveau (fondu enchaine)
			Storyboard fade = new Storyboard();
			DoubleAnimation anim = new DoubleAnimation
			{
				From = 0.0,
				To = 1.0,
				Duration = TimeSpan.FromMilliseconds(600.0)
			};
			Storyboard.SetTarget((Timeline)(object)anim, (DependencyObject)NowPlayingBlurredBackground);
			Storyboard.SetTargetProperty((Timeline)(object)anim, "Opacity");
			fade.Children.Add((Timeline)(object)anim);
			fade.Begin();
		}

		public void NavigateToNowPlaying(Track track, bool isGoingBack = false)
		{
			((UIElement)SettingsContainer).Visibility = Visibility.Collapsed;
			((UIElement)ContentFrame).Visibility = Visibility.Visible;
			if (((ContentControl)ContentFrame).Content is NowPlayingPage nowPlayingPage)
			{
				nowPlayingPage.UpdateTrackInfo(track);
				DeselectSidebarForNowPlaying();
				SetNowPlayingMode(isActive: true, track.Id);
				AnimateTrackChange(isGoingBack);
				return;
			}
			NowPlayingPage nowPlayingPage2 = new NowPlayingPage();
			((ContentControl)ContentFrame).Content = nowPlayingPage2;
			nowPlayingPage2.UpdateTrackInfo(track);
			SetNowPlayingMode(isActive: true, track.Id);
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
		}

		// Deselectionne la sidebar (dont Settings) quand on passe en mode cover centrale.
		// Necessaire aussi quand ContentFrame contient deja NowPlayingPage (retour depuis Settings).
		private void DeselectSidebarForNowPlaying()
		{
			if (RootNav.SelectedItem == DummyEndItem)
			{
				return;
			}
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
		}

		/// <summary>Son en cours pour l'interface : celui de la bibliotheque, ou un son ouvert depuis Windows (non present dans la bibliotheque).</summary>
		private Track GetCurrentTrackForUi()
		{
			if (_currentIndex >= 0 && _currentIndex < _library.Count)
			{
				return _library[_currentIndex];
			}
			return _nowPlayingTrack;
		}

		private void NowPlayingCover_Tapped(object sender, TappedRoutedEventArgs e)
		{
			AnimationHelper.ApplyBouncyScale((UIElement)NowPlayingCoverBorder, 1f);
			// Son ouvert depuis Windows (absent de la bibliotheque, _currentIndex = -1) : on ouvre quand meme la vue "grosse cover" (avec la cover par defaut si pas de pochette).
			Track npTrack = GetCurrentTrackForUi();
			if (npTrack != null)
			{
				NavigateToNowPlaying(npTrack);
			}
		}

		private void NowPlayingCenterCover_Tapped(object sender, TappedRoutedEventArgs e)
		{
			SetNowPlayingMode(false, null);
			if (_lastNavSelectedItem != null)
			{
				RestoreSidebarSelection();
			}
			else
			{
				NavigateToSidebarItem("library", isSettings: false);
			}
		}

		private void NowPlayingCenterCover_PointerEntered(object sender, PointerRoutedEventArgs e)
		{
			SetNowPlayingCenterCoverScale(1.03f, animate: true);
		}

		private void NowPlayingCenterCover_PointerExited(object sender, PointerRoutedEventArgs e)
		{
			SetNowPlayingCenterCoverScale(1f, animate: true);
		}

		// Agrandissement au survol de la grosse cover, via le compositeur (Visual.Scale).
		// Avant : le survol REMPLACAIT le RenderTransform de la cover par un nouveau CompositeTransform, ce qui detachait
		// NowPlayingCenterCoverTransform (translation X/Y : arrivee du son suivant, entree / sortie du mode grosse cover). Apres un survol,
		// la nouvelle cover n'arrivait donc plus de la droite : elle apparaissait directement au centre.
		private Storyboard? _npCenterScaleStoryboard;

		private void SetNowPlayingCenterCoverScale(float scale, bool animate)
		{
			if (!animate)
			{
				// Une animation terminee garde la main sur la valeur : sans Stop(), les affectations ci-dessous restent sans effet.
				_npCenterScaleStoryboard?.Stop();
				_npCenterScaleStoryboard = null;
				NowPlayingCenterCoverTransform.ScaleX = scale;
				NowPlayingCenterCoverTransform.ScaleY = scale;
				return;
			}
			Storyboard sb = new Storyboard();
			foreach (string prop in new[] { "ScaleX", "ScaleY" })
			{
				DoubleAnimation a = new DoubleAnimation { To = scale, Duration = TimeSpan.FromMilliseconds(250.0), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
				Storyboard.SetTarget(a, NowPlayingCenterCoverTransform);
				Storyboard.SetTargetProperty(a, prop);
				sb.Children.Add(a);
			}
			_npCenterScaleStoryboard = sb;
			sb.Begin();
		}
	}
