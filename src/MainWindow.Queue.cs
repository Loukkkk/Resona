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

	// File d'attente et lecture aleatoire.
	public sealed partial class MainWindow
	{
		private bool IsCurrentQueueFromLibrary()
		{
			if (_queue == null || _queue.Count <= 1) return false;

			if (ReferenceEquals(_queue, _library)) return true;

			if (!string.IsNullOrEmpty(_queueSourceName))
			{
				if (string.Equals(_queueSourceName, Strings.Current.MainWindow_UpNext_FromLibrary, StringComparison.OrdinalIgnoreCase))
					return true;
				if (string.Equals(_queueSourceName, "Depuis la bibliothèque", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(_queueSourceName, "From library", StringComparison.OrdinalIgnoreCase))
					return true;
			}

			return false;
		}

		private void RegenerateShuffleUpcoming(bool includeCurrent = false)
		{
			_shuffleUpcoming.Clear();
			if (_queue == null || _queue.Count == 0)
			{
				return;
			}
			List<Track> list = _queue.ToList();

			if (App.Settings.Current.WeightedShuffleEnabled && IsCurrentQueueFromLibrary() && list.Count > 3)
			{
				ApplyWeightedShuffle(list);
			}
			else
			{
				Random random = new Random();
				for (int num = list.Count - 1; num > 0; num--)
				{
					int num2 = random.Next(num + 1);
					Track value = list[num2];
					Track value2 = list[num];
					list[num] = value;
					list[num2] = value2;
				}
			}

			if (list.Count > 1 && list[0].Id == _nowPlayingId)
			{
				Track value3 = list[0];
				list[0] = list[list.Count - 1];
				list[list.Count - 1] = value3;
			}
			_shuffleUpcoming.AddRange(list);
			if (!includeCurrent)
			{
				_shuffleUpcoming.RemoveAll((Track t) => t.Id == _nowPlayingId);
			}
		}

		private void ApplyWeightedShuffle(List<Track> list)
		{
			if (list.Count <= 2) return;

			var lastPlayedDict = App.PlayHistory?.GetLastPlayedUtcByTrackId() ?? new Dictionary<string, DateTime>();
			DateTime nowUtc = DateTime.UtcNow;
			var sessionRecentIds = new HashSet<string>(_playbackHistory.Take(15).Select(t => t.Id), StringComparer.OrdinalIgnoreCase);

			var random = new Random();
			var scoredList = new List<(Track track, double key)>(list.Count);

			foreach (var track in list)
			{
				double weight = 100.0;

				int playCount = App.PlayStats?.GetPlayCount(track.Id) ?? 0;
				if (playCount > 0)
				{
					weight /= (1.0 + 0.15 * playCount);
				}

				if (lastPlayedDict.TryGetValue(track.Id, out DateTime lastUtc))
				{
					double hoursSince = (nowUtc - lastUtc).TotalHours;
					if (hoursSince < 2.0)
					{
						weight *= 0.05;
					}
					else if (hoursSince < 6.0)
					{
						weight *= 0.20;
					}
					else if (hoursSince < 24.0)
					{
						weight *= 0.50;
					}
					else if (hoursSince < 48.0)
					{
						weight *= 0.80;
					}
				}

				if (sessionRecentIds.Contains(track.Id))
				{
					weight *= 0.10;
				}

				if (weight < 0.001) weight = 0.001;

				double u = random.NextDouble();
				if (u <= 0.0) u = 0.0000001;
				double key = Math.Pow(u, 1.0 / weight);

				scoredList.Add((track, key));
			}

			scoredList.Sort((a, b) => b.key.CompareTo(a.key));

			for (int i = 0; i < scoredList.Count; i++)
			{
				list[i] = scoredList[i].track;
			}

			DeclusterArtists(list);
		}

		private static void DeclusterArtists(List<Track> list)
		{
			for (int i = 0; i < list.Count - 1; i++)
			{
				string artist1 = list[i].Artist?.Trim() ?? "";
				if (string.IsNullOrEmpty(artist1)) continue;

				string artist2 = list[i + 1].Artist?.Trim() ?? "";
				if (!string.IsNullOrEmpty(artist2) && string.Equals(artist1, artist2, StringComparison.OrdinalIgnoreCase))
				{
					int swapIdx = -1;
					for (int j = i + 2; j < Math.Min(list.Count, i + 9); j++)
					{
						string artistNext = list[j].Artist?.Trim() ?? "";
						if (!string.Equals(artistNext, artist1, StringComparison.OrdinalIgnoreCase))
						{
							swapIdx = j;
							break;
						}
					}

					if (swapIdx != -1)
					{
						Track temp = list[i + 1];
						list[i + 1] = list[swapIdx];
						list[swapIdx] = temp;
					}
				}
			}
		}

		public void AddToQueue(Track track)
		{
			if (_togetherActive) { TogetherAdd(track); return; }
			AddToQueueLocal(track);
		}

		private void AddToQueueLocal(Track track)
		{
			_manualQueue.Add(track);
			_queuePageInstance?.SetQueue(_manualQueue);
			SaveManualQueue();
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateUpNextPanel();
			});
		}

		public void RemoveFromQueue(Track track)
		{
			if (_togetherActive) { TogetherRemove(track); return; }
			RemoveFromQueueLocal(track);
		}

		private void RemoveFromQueueLocal(Track track)
		{
			_manualQueue.Remove(track);
			_queuePageInstance?.SetQueue(_manualQueue);
			SaveManualQueue();
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateUpNextPanel();
			});
		}

		public void EnableContinuousPlaybackIfOff()
		{
			if (_playbackMode == PlaybackMode.Off)
			{
				_playbackMode = PlaybackMode.RepeatAll;
				App.Settings.Current.SavedPlaybackMode = (int)_playbackMode;
				TogetherBroadcastPlaybackMode();
				RepeatIcon.Glyph = "\ue8ee";
				((IconElement)RepeatIcon).Foreground = (Brush)Application.Current.Resources["SystemControlHighlightAccentBrush"];
				ToolTipService.SetToolTip((DependencyObject)RepeatButton, (object)(Strings.Current.IsFr ? "Répéter la liste" : "Repeat all"));
			}
		}

		private void RestoreManualQueue()
		{
			_manualQueue.Clear();
			if (App.Settings.Current.SavedQueueIds != null && _library != null)
			{
				foreach (string id in App.Settings.Current.SavedQueueIds)
				{
					Track track = _library.FirstOrDefault((Track t) => t.Id == id);
					if (track != null)
					{
						_manualQueue.Add(track);
					}
				}
			}
			_queuePageInstance?.SetQueue(_manualQueue);
		}

		private void SaveManualQueue()
		{
			if (_togetherActive) return;   // la file d'avant la session reste intacte dans les reglages
			SaveManualQueueLocal();
		}

		private void SaveManualQueueLocal()
		{
			App.Settings.Current.SavedQueueIds = _manualQueue.Select((Track t) => t.Id).ToList();
			App.Settings.SaveAsync();
		}

		public void ClearQueue()
		{
			if (_togetherActive) { Resona.Social.ListenService.Instance.ClearQueue(); return; }
			ClearQueueLocal();
		}

		private void ClearQueueLocal()
		{
			_manualQueue.Clear();
			_queuePageInstance?.SetQueue(_manualQueue);
			SaveManualQueue();
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateUpNextPanel();
			});
		}

				public void RefreshQueueIfMatches(List<Track> queueReference)
		{
			if (_queue == queueReference && _nowPlayingId != null)
			{
				_queueIndex = _queue.FindIndex(t => t.Id == _nowPlayingId);
				if (_playbackMode == PlaybackMode.Shuffle)
				{
					RegenerateShuffleUpcoming();
				}
				((Window)this).DispatcherQueue.TryEnqueue((Microsoft.UI.Dispatching.DispatcherQueueHandler)delegate
				{
					UpdateUpNextPanel();
				});
			}
		}

public void UpdateQueue(List<Track> newQueue)
		{
			if (_togetherActive) { TogetherReorder(newQueue); return; }
			UpdateQueueLocal(newQueue);
		}

		private void UpdateQueueLocal(List<Track> newQueue)
		{
			_manualQueue.Clear();
			_manualQueue.AddRange(newQueue);
			_queuePageInstance?.SetQueue(_manualQueue);
			SaveManualQueue();
			((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
			{
				UpdateUpNextPanel();
			});
		}
	}
