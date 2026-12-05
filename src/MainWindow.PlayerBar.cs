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

	// Barre du lecteur : affichage, disposition des boutons et volume.
	public sealed partial class MainWindow
	{
		private double GetBaseVolumeSliderWidth()
		{
			bool lyricsEnabled = App.Settings.Current.LyricsEnabled;
			bool enableUpNextPanel = App.Settings.Current.EnableUpNextPanel;
			if (lyricsEnabled)
			{
				return enableUpNextPanel ? 100 : 130;
			}
			return enableUpNextPanel ? 130 : 160;
		}

		private void UpdateVolumeSliderWidth()
		{
			if (!(VolumeSlider == (Slider)null))
			{
				double baseVolumeSliderWidth = GetBaseVolumeSliderWidth();
				double num = Math.Clamp((double)((Window)this).AppWindow.Size.Width * 0.1, 80.0, 150.0);
				((FrameworkElement)VolumeSlider).Width = Math.Max(baseVolumeSliderWidth, num + 30.0);
			}
		}

		private void UpdatePlaybackControlsCentering()
		{
			if (!(PlaybackControlsPanel == (StackPanel)null))
			{
				double num = 0.0;
				if (App.Settings.Current.LyricsEnabled)
				{
					num += 42.0;
				}
				if (App.Settings.Current.EnableUpNextPanel)
				{
					num += 42.0;
				}
				if (App.Settings.Current.EnableMiniPlayerButton)
				{
					num += 42.0;
				}
                if (App.Settings.Current.EnableFavoriteButton)
                {
                    num += 42.0;
                }
                if (App.Settings.Current.EnableEqualizerQuickButton)
                {
                    num += 42.0;
                }
				double num2 = num / 2.0;
				double num3 = ((Window)this).AppWindow.Size.Width;
				double num4 = Math.Max(1.0, 700.0);
				double num5 = Math.Clamp((num3 - 1200.0) / num4, 0.0, 1.0);
				double num6 = num2 * (1.0 - num5);
				((FrameworkElement)PlaybackControlsPanel).Margin = new Thickness(0.0, 0.0, num6, 0.0);
			}
		}

		private void VolumeMuteButton_Click(object sender, RoutedEventArgs e)
		{
			if (((RangeBase)VolumeSlider).Value > 0.0)
			{
				_previousVolume = ((RangeBase)VolumeSlider).Value;
				((RangeBase)VolumeSlider).Value = 0.0;
			}
			else
			{
				((RangeBase)VolumeSlider).Value = ((_previousVolume > 0.0) ? _previousVolume : 50.0);
			}
		}

		private void VolumeSlider_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
		{
			int mouseWheelDelta = e.GetCurrentPoint((UIElement)VolumeSlider).Properties.MouseWheelDelta;
			double num = ((mouseWheelDelta > 0) ? 5 : (-5));
			double val = ((RangeBase)VolumeSlider).Value + num;
			((RangeBase)VolumeSlider).Value = Math.Max(0.0, Math.Min(100.0, val));
			e.Handled = true;
		}

		private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
		{
			if (sender == MiniVolumeSlider && VolumeSlider != (Slider)null)
			{
				((RangeBase)VolumeSlider).Value = e.NewValue;
			}
			if (sender == VolumeSlider && MiniVolumeSlider != (Slider)null)
			{
				((RangeBase)MiniVolumeSlider).Value = e.NewValue;
			}
			if (VolumeIcon != (FontIcon)null)
			{
				if (e.NewValue <= 0.0)
				{
					VolumeIcon.Glyph = "\ue74f";
				}
				else if (e.NewValue < 33.0)
				{
					VolumeIcon.Glyph = "\ue992";
				}
				else if (e.NewValue < 66.0)
				{
					VolumeIcon.Glyph = "\ue993";
				}
				else
				{
					VolumeIcon.Glyph = "\ue767";
				}
				if (MiniVolumeIcon != (FontIcon)null)
				{
					MiniVolumeIcon.Glyph = VolumeIcon.Glyph;
				}
			}
			if (App.AudioEngine != null)
			{
				App.AudioEngine.SetUserVolume((float)(((RangeBase)VolumeSlider).Value / 100.0));
				if (App.Settings != null && App.Settings.Current != null)
				{
					App.Settings.Current.Volume = ((RangeBase)VolumeSlider).Value;
					App.Settings.SaveAsync();
				}
			}
		}

		private void ShowPlayerBar()
		{
			if ((int)((UIElement)PlayerBar).Visibility > 0)
			{
				// L'apparition de la barre reserve sa place d'un coup : les elements ancres en bas (Parametres du menu, paginations...)
				// sauteraient. On leur pose une animation implicite de position AVANT le changement de layout : ils glissent vers leur
				// nouvelle place, au meme rythme que la barre.
				BeginSmoothLayoutShift(RootNav);
				// Pendant l'apparition, la cover ne joue pas son propre fondu : elle arrive avec la barre (MainWindow.TrackTransition.cs).
				_playerCoverNoFadeUntil = Environment.TickCount64 + 800;
				((UIElement)PlayerBar).Visibility = Visibility.Visible;
				((UIElement)PlayerBar).Opacity = 0.0;
				RefreshOverlayTheme(PlayerBar);
				// Plus d'animation de Height (relayout complet de l'app a chaque image = lag) : l'espace est reserve d'un coup,
				// seule la barre glisse / apparait via des animations independantes (thread compositeur).
				((DependencyObject)PlayerBar).ClearValue(FrameworkElement.HeightProperty);
				if (App.Settings.Current.PlayerGradientOverflowEnabled && App.Settings.Current.PlayerGradientEnabled && App.Settings.Current.Backdrop.IsSolidLike())
				{
					((UIElement)PlayerGradientOverflow).Visibility = Visibility.Visible;
					((UIElement)PlayerGradientFadeLayer).Visibility = Visibility.Visible;
				}
				// Apparition "organique" : la barre monte depuis le bas avec une courbe expo-out (demarrage vif, atterrissage tres doux),
				// le fondu est un peu plus court que le glissement (MainWindow.PlayerBarEntrance.cs). Cote XAML, la barre est deja dans son etat final.
				((UIElement)PlayerBar).RenderTransform = (Transform)new TranslateTransform();
				((UIElement)PlayerBar).Opacity = 1.0;
				// Le degrade qui deborde du lecteur monte depuis le bas avec la barre.
				bool slideGradient = ((UIElement)PlayerGradientOverflow).Visibility == Visibility.Visible && !_isNowPlayingModeActive;
				if (slideGradient) ((DependencyObject)PlayerGradientOverflow).ClearValue(UIElement.RenderTransformProperty);
				// Le layout (place reservee de la barre) est applique maintenant, et chaque element qui a bouge est ramene visuellement
				// a son ancienne position puis glisse vers la nouvelle, en meme temps que la barre.
				PrepareSmoothLayoutShift(RootNav, TimeSpan.FromMilliseconds(650.0));
				AnimatePlayerBarEntrance(slideGradient);
			}
		}

		// Transition douce d'un changement de layout ponctuel (ici : la barre du lecteur reserve sa place d'un coup).
		// Methode deterministe, sans animation implicite : "Begin" releve la position de chaque element visible AVANT le changement,
		// "Finish" force le layout, mesure de combien chaque element a bouge, puis le ramene visuellement a son ancienne place
		// (Translation) et l'anime vers sa nouvelle place. Seule la position RELATIVE au parent est animee (le parent entraine ses enfants).
		// On ne descend pas dans les ScrollViewer (listes virtualisees, defilement) pour ne jamais gener le scroll.
		private sealed class LayoutShiftItem
		{
			public UIElement Element = null!;
			public int Parent;
			public double OldX;
			public double OldY;
			public double OldH;
		}

		private readonly List<LayoutShiftItem> _layoutShiftItems = new List<LayoutShiftItem>();

		private void BeginSmoothLayoutShift(UIElement root)
		{
			_layoutShiftItems.Clear();
			try
			{
				CollectLayoutShiftItems(root, root, -1, 0);
			}
			catch
			{
				_layoutShiftItems.Clear();
			}
		}

		private void CollectLayoutShiftItems(DependencyObject node, UIElement root, int parentIndex, int depth)
		{
			if (_layoutShiftItems.Count >= 800 || depth > 40) return;
			int childCount = VisualTreeHelper.GetChildrenCount(node);
			for (int i = 0; i < childCount; i++)
			{
				DependencyObject child = VisualTreeHelper.GetChild(node, i);
				int myIndex = parentIndex;
				if (child is UIElement ui)
				{
					if (ui.Visibility != Visibility.Visible) continue;
					try
					{
						Point p = ui.TransformToVisual(root).TransformPoint(new Point(0.0, 0.0));
						_layoutShiftItems.Add(new LayoutShiftItem { Element = ui, Parent = parentIndex, OldX = p.X, OldY = p.Y, OldH = ui.ActualSize.Y });
						myIndex = _layoutShiftItems.Count - 1;
					}
					catch
					{
					}
					if (child is ScrollViewer) continue;
				}
				CollectLayoutShiftItems(child, root, myIndex, depth + 1);
			}
		}

		// Elements effectivement animes (pour remettre leur Translation a la valeur de base une fois le vrai layout applique).
		private sealed class LayoutShiftAnimated
		{
			public UIElement Element = null!;
			public Microsoft.UI.Composition.Visual Visual = null!;
			public System.Numerics.Vector3 BaseTranslation;
		}

		private readonly List<LayoutShiftAnimated> _layoutShiftAnimated = new List<LayoutShiftAnimated>();
		// Elements qui RETRECISSENT avec le nouveau layout (liste de sons, contenu des pages...) : leur bas est masque progressivement (InsetClip).
		private readonly List<Microsoft.UI.Composition.Visual> _layoutShiftClipped = new List<Microsoft.UI.Composition.Visual>();
		private DispatcherTimer? _layoutShiftTimer;

		// Principe : les elements qui doivent bouger sont animes ALORS QUE RootNav garde encore son ancienne taille (marge basse negative) :
		// ils ne sont donc jamais rognes par les limites du menu / de la page (c'etait la cause du "on ne voit que la fin"), et restent
		// toujours au-dessus de la barre puisqu'ils montent au meme rythme qu'elle. A la fin, le VRAI layout est applique d'un coup et les
		// decalages sont remis a zero dans le meme instant : positions finales identiques, donc aucun saut visible.
		private void PrepareSmoothLayoutShift(UIElement root, TimeSpan duration)
		{
			if (_layoutShiftItems.Count == 0) return;
			bool marginApplied = false;
			try
			{
				// 1) Layout final (barre visible, place reservee) : on releve de combien chaque element a bouge.
				((UIElement)RootGrid).UpdateLayout();
				double barHeight = ((FrameworkElement)PlayerBar).ActualHeight;
				if (barHeight < 1.0) return;

				int n = _layoutShiftItems.Count;
				double[] dxs = new double[n];
				double[] dys = new double[n];
				double[] rxs = new double[n];
				double[] rys = new double[n];
				double[] shrinks = new double[n];
				for (int i = 0; i < n; i++)
				{
					LayoutShiftItem item = _layoutShiftItems[i];
					double dx = 0.0, dy = 0.0;
					try
					{
						Point p = item.Element.TransformToVisual(root).TransformPoint(new Point(0.0, 0.0));
						dx = p.X - item.OldX;   // deplacement ancien -> nouveau (negatif = vers le haut / la gauche)
						dy = p.Y - item.OldY;
					}
					catch
					{
					}
					dxs[i] = dx;
					dys[i] = dy;
					// Le parent (ajoute avant l'enfant) entraine deja son propre deplacement : on n'anime que le surplus.
					rxs[i] = dx - (item.Parent >= 0 ? dxs[item.Parent] : 0.0);
					rys[i] = dy - (item.Parent >= 0 ? dys[item.Parent] : 0.0);
					shrinks[i] = item.OldH - item.Element.ActualSize.Y;   // > 0 : l'element perd de la hauteur avec le nouveau layout
				}

				// 2) On redonne a RootNav son ancienne taille : le layout redevient identique a celui d'avant l'apparition de la barre.
				((FrameworkElement)RootNav).Margin = new Thickness(0.0, 0.0, 0.0, -barHeight);
				marginApplied = true;
				((UIElement)RootGrid).UpdateLayout();

				// 3) Animation de chaque element de son ancienne position (layout actuel) vers la nouvelle.
				Microsoft.UI.Composition.Compositor compositor = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(root).Compositor;
				var ease = compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.16f, 1f), new System.Numerics.Vector2(0.3f, 1f));
				_layoutShiftAnimated.Clear();
				_layoutShiftClipped.Clear();
				for (int i = 0; i < n; i++)
				{
					double rx = rxs[i];
					double ry = rys[i];

					// Zone qui doit se faire recouvrir par la barre : son bas est masque progressivement (au meme rythme que la barre)
					// au lieu de disparaitre d'un coup quand le vrai layout est applique.
					double shrink = shrinks[i];
					if (shrink > 0.5 && shrink < 700.0 && _layoutShiftItems[i].Element.Clip == null)
					{
						try
						{
							Microsoft.UI.Composition.Visual clipVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_layoutShiftItems[i].Element);
							var inset = compositor.CreateInsetClip(0f, 0f, 0f, 0f);
							clipVisual.Clip = inset;
							var clipAnim = compositor.CreateScalarKeyFrameAnimation();
							clipAnim.InsertKeyFrame(0f, 0f);
							clipAnim.InsertKeyFrame(1f, (float)shrink, ease);
							clipAnim.Duration = duration;
							inset.StartAnimation("BottomInset", clipAnim);
							_layoutShiftClipped.Add(clipVisual);
						}
						catch
						{
						}
					}

					if (Math.Abs(rx) < 0.5 && Math.Abs(ry) < 0.5) continue;
					if (Math.Abs(rx) > 700.0 || Math.Abs(ry) > 700.0) continue;
					try
					{
						UIElement element = _layoutShiftItems[i].Element;
						Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(element, true);
						Microsoft.UI.Composition.Visual visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
						System.Numerics.Vector3 baseT = element.Translation;   // conserve un eventuel Translation existant (ombres, etc.)
						var anim = compositor.CreateVector3KeyFrameAnimation();
						anim.InsertKeyFrame(0f, baseT);
						anim.InsertKeyFrame(1f, new System.Numerics.Vector3(baseT.X + (float)rx, baseT.Y + (float)ry, baseT.Z), ease);
						anim.Duration = duration;
						visual.StartAnimation("Translation", anim);
						_layoutShiftAnimated.Add(new LayoutShiftAnimated { Element = element, Visual = visual, BaseTranslation = baseT });
					}
					catch
					{
					}
				}

				// 4) Fin d'animation : vrai layout + remise a zero des decalages, dans le meme instant.
				_layoutShiftTimer?.Stop();
				_layoutShiftTimer = new DispatcherTimer { Interval = duration + TimeSpan.FromMilliseconds(40.0) };
				_layoutShiftTimer.Tick += delegate
				{
					FinalizeSmoothLayoutShift();
				};
				_layoutShiftTimer.Start();
			}
			catch
			{
				// Purement cosmetique : en cas d'erreur, on applique tout de suite le layout final (les elements sautent comme avant)
				if (marginApplied) FinalizeSmoothLayoutShift();
			}
			finally
			{
				_layoutShiftItems.Clear();
			}
		}

		private void FinalizeSmoothLayoutShift()
		{
			_layoutShiftTimer?.Stop();
			_layoutShiftTimer = null;
			try
			{
				((FrameworkElement)RootNav).Margin = new Thickness(0.0);
				((UIElement)RootGrid).UpdateLayout();
				foreach (Microsoft.UI.Composition.Visual cv in _layoutShiftClipped)
				{
					try { cv.Clip = null; } catch { }
				}
				_layoutShiftClipped.Clear();
				foreach (LayoutShiftAnimated a in _layoutShiftAnimated)
				{
					try
					{
						a.Visual.StopAnimation("Translation");
						// L'animation tournait cote compositeur : la propriete XAML Translation valait deja "base" (affecter la meme valeur ne fait rien),
						// alors que le visuel est reste sur la valeur finale animee. On remet donc la valeur de base DIRECTEMENT sur le visuel.
						a.Visual.Properties.InsertVector3("Translation", a.BaseTranslation);
						a.Element.Translation = a.BaseTranslation;
					}
					catch
					{
					}
				}
			}
			finally
			{
				_layoutShiftAnimated.Clear();
			}
		}

		public void UpdateMiniPlayerButtonVisibility()
		{
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				if (MiniPlayerToggleBtn != (Button)null)
				{
					((UIElement)MiniPlayerToggleBtn).Visibility = (App.Settings.Current.EnableMiniPlayerButton ? Visibility.Visible : Visibility.Collapsed);
				}
				UpdatePlaybackControlsCentering();
			});
		}

				public void UpdatePlayerBarButtonsVisibility()
		{
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				var favVis = App.Settings.Current.EnableFavoriteButton ? Visibility.Visible : Visibility.Collapsed;
				if (NowPlayingFavoriteButton != null) ((UIElement)NowPlayingFavoriteButton).Visibility = favVis;
				if (MiniNowPlayingFavoriteButton != null) ((UIElement)MiniNowPlayingFavoriteButton).Visibility = favVis;

				var eqVis = App.Settings.Current.EnableEqualizerQuickButton ? Visibility.Visible : Visibility.Collapsed;
				if (EqualizerQuickButton != null) ((UIElement)EqualizerQuickButton).Visibility = eqVis;
				if (MiniEqualizerQuickButton != null) ((UIElement)MiniEqualizerQuickButton).Visibility = eqVis;
                UpdatePlaybackControlsCentering();
			});
		}

		public void UpdateUpNextPanelVisibility()
		{
			if (UpNextToggleBtn != (Button)null)
			{
				((UIElement)UpNextToggleBtn).Visibility = (App.Settings.Current.EnableUpNextPanel ? Visibility.Visible : Visibility.Collapsed);
				ApplyLyricsButtonVisibility(); UpdatePlayerButtonsColor();
				if (!App.Settings.Current.EnableUpNextPanel && _isUpNextPanelOpen)
				{
					_isUpNextPanelOpen = false;
					((UIElement)UpNextPanel).Visibility = Visibility.Collapsed;
				}
			}
		}
	}
