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

	// Barre de progression : dessin, clic, glissement et deplacement dans le son.
	public sealed partial class MainWindow
	{
		private void ProgressSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
		{
			if (sender == MiniProgressSlider && ProgressSlider != (Slider)null)
			{
				((RangeBase)ProgressSlider).Value = e.NewValue;
			}
			if (sender == ProgressSlider && MiniProgressSlider != (Slider)null)
			{
				((RangeBase)MiniProgressSlider).Value = e.NewValue;
			}
			UpdateCustomProgress();
		}

		private void ProgressSlider_SizeChanged(object sender, SizeChangedEventArgs e)
		{
			UpdateCustomProgress();
		}

		private void UpdateCustomProgress()
		{
			if (ProgressSlider != (Slider)null && CustomProgressFill != (Grid)null && CustomProgressThumb != (Grid)null && CustomProgressTrack != (Grid)null)
			{
				double num = Math.Max(0.001, ((RangeBase)ProgressSlider).Maximum);
				double num2 = ((RangeBase)ProgressSlider).Value / num;
				double actualWidth = ((FrameworkElement)CustomProgressTrack).ActualWidth;
				if (actualWidth > 0.0)
				{
					double num3 = actualWidth * num2;
					((FrameworkElement)CustomProgressFill).Width = num3;
					((FrameworkElement)CustomProgressThumb).Margin = new Thickness(num3 + 5.0, 0.0, 0.0, 0.0);   // +5 : la zone de la barre depasse de 5 px de chaque cote (voir MainWindow.xaml), pour que le curseur agrandi ne soit pas coupe
				}
			}
			if (MiniProgressSlider != (Slider)null && MiniCustomProgressFill != (Grid)null && MiniCustomProgressTrack != (Grid)null)
			{
				double num4 = Math.Max(0.001, ((RangeBase)MiniProgressSlider).Maximum);
				double num5 = ((RangeBase)MiniProgressSlider).Value / num4;
				double actualWidth2 = ((FrameworkElement)MiniCustomProgressTrack).ActualWidth;
				if (actualWidth2 > 0.0)
				{
					double width = actualWidth2 * num5;
					((FrameworkElement)MiniCustomProgressFill).Width = width;
				}
			}
		}

		private void ProgressSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
		{
			_isSliderDragging = true;
			ApplySliderPointer(sender, e);
		}

		// Pendant le maintien du clic : le drag natif du Slider a son propre calcul de position, on repasse derriere lui.
		private void ProgressSlider_PointerMoved(object sender, PointerRoutedEventArgs e)
		{
			if (_isSliderDragging && sender is Slider slider && e.GetCurrentPoint((UIElement)slider).IsInContact)
			{
				ApplySliderPointer(slider, e);
			}
		}

		// Place la valeur pour que le curseur dessine (barre custom, lecteur normal et mini) soit exactement sous le pointeur :
		// son centre va de 9 px a (largeur - 9 px) dans le repere du Slider (voir UpdateCustomProgress).
		private void ApplySliderPointer(object sender, PointerRoutedEventArgs e)
		{
			if (sender is not Slider slider) return;
			double width = ((FrameworkElement)slider).ActualWidth;
			if (width <= 0.0) return;
			const double pad = 9.0;
			double x = e.GetCurrentPoint((UIElement)slider).Position.X;
			double ratio = Math.Clamp((x - pad) / Math.Max(1.0, width - 2.0 * pad), 0.0, 1.0);
			((RangeBase)slider).Value = ((RangeBase)slider).Minimum + ratio * (((RangeBase)slider).Maximum - ((RangeBase)slider).Minimum);
		}

		// Juste apres un deplacement manuel, le moteur audio met un instant a annoncer la nouvelle position (un peu en arriere de la cible) :
		// on affiche la position visee, qui avance seule, jusqu'a ce qu'il l'ait rejointe, pour que le curseur ne recule pas.
		private long _seekHoldTick;
		private double _seekHoldTargetSec;
		private Track? _seekHoldTrack;

		private void BeginSeekHold(double targetSeconds)
		{
			_seekHoldTick = Environment.TickCount64;
			_seekHoldTargetSec = targetSeconds;
			_seekHoldTrack = App.AudioEngine.CurrentTrack;
		}

		private TimeSpan ApplySeekHold(TimeSpan reported)
		{
			if (_seekHoldTick == 0) return reported;
			long elapsedMs = Environment.TickCount64 - _seekHoldTick;
			bool playing = (int)App.AudioEngine.State == 1;
			double expected = _seekHoldTargetSec + (playing ? elapsedMs / 1000.0 : 0.0);
			double total = App.AudioEngine.TotalDuration.TotalSeconds;
			if (total > 0.0) expected = Math.Min(expected, total);
			double gap = reported.TotalSeconds - expected;
			// Les premiers instants, une position proche ne suffit pas (elle peut encore reculer) : on attend au moins 150 ms.
			bool caughtUp = elapsedMs >= 150 && gap >= -0.05 && gap <= 0.3;
			if (caughtUp || elapsedMs > 700 || !ReferenceEquals(_seekHoldTrack, App.AudioEngine.CurrentTrack) || _trackLoading)
			{
				_seekHoldTick = 0;
				_seekHoldTrack = null;
				return reported;
			}
			return TimeSpan.FromSeconds(expected);
		}

		private void ProgressSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
		{
			if (_isSliderDragging) ApplySliderPointer(sender, e);
			if (_togetherActive) { TogetherSeekToSlider(); _isSliderDragging = false; return; }
			ProgressSliderReleasedLocal(sender, e);
		}

		private void ProgressSliderReleasedLocal(object sender, PointerRoutedEventArgs e)
		{
			if (TryReplayEndedLocalTrack(((RangeBase)ProgressSlider).Value)) { _isSliderDragging = false; return; }   // son fini en lecture simple : on le relance depuis l'endroit clique
			TimeSpan totalDuration = App.AudioEngine.TotalDuration;
			if (totalDuration.TotalSeconds > 0.0)
			{
				_lastSeekTick = Environment.TickCount64;
				App.AudioEngine.Seek(TimeSpan.FromSeconds(((RangeBase)ProgressSlider).Value));
				BeginSeekHold(((RangeBase)ProgressSlider).Value);
				// La barre de progression Discord suit le deplacement dans le son.
				App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack, isPlaying: (int)App.AudioEngine.State == 1, position: TimeSpan.FromSeconds(((RangeBase)ProgressSlider).Value));
				if ((int)App.AudioEngine.State == 0 && ((RangeBase)ProgressSlider).Value < totalDuration.TotalSeconds)
				{
					App.AudioEngine.Resume();
					App.DiscordRpc?.UpdatePresence(App.AudioEngine.CurrentTrack, isPlaying: true);
					try
					{
						if (_smtc != (SystemMediaTransportControls)null)
						{
							_smtc.PlaybackStatus = MediaPlaybackStatus.Playing;
						}
					}
					catch
					{
					}
					PlayPauseIcon.Glyph = "\ue769";
					if (MiniPlayPauseIcon != (FontIcon)null)
					{
						MiniPlayPauseIcon.Glyph = "\ue769";
					}
					((FrameworkElement)PlayPauseIcon).Margin = new Thickness(0.0);
					if (MiniPlayPauseIcon != (FontIcon)null)
					{
						((FrameworkElement)MiniPlayPauseIcon).Margin = new Thickness(0.0);
					}
					UpdateTaskbarPlayPauseIcon();
				}
			}
			_isSliderDragging = false;
		}
	}
