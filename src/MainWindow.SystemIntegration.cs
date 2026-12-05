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

	// Integration a Windows : types natifs (COM / Win32), raccourci, barre des taches, commandes multimedia.
	public sealed partial class MainWindow
	{
		[ComImport]
		[Guid("00021401-0000-0000-C000-000000000046")]
		internal class ShellLink
		{
		}

		[ComImport]
		[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
		[Guid("000214F9-0000-0000-C000-000000000046")]
		internal interface IShellLink
		{
			void GetPath([Out][MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, out nint pfd, int fFlags);

			void GetIDList(out nint ppidl);

			void SetIDList(nint pidl);

			void GetDescription([Out][MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);

			void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);

			void GetWorkingDirectory([Out][MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);

			void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);

			void GetArguments([Out][MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);

			void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);

			void GetHotkey(out short pwHotkey);

			void SetHotkey(short wHotkey);

			void GetShowCmd(out int piShowCmd);

			void SetShowCmd(int iShowCmd);

			void GetIconLocation([Out][MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);

			void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);

			void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);

			void Resolve(nint hwnd, int fFlags);

			void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
		}

		[ComImport]
		[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
		[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
		internal interface IPropertyStore
		{
			void GetCount(out uint cProps);

			void GetAt(uint iProp, out object pkey);

			void GetValue(ref PropertyKey key, out object pv);

			void SetValue(ref PropertyKey key, ref PropVariant propvar);

			void Commit();
		}

		[ComImport]
		[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
		[Guid("0000010b-0000-0000-C000-000000000046")]
		internal interface IPersistFile
		{
			void GetClassID(out Guid pClassID);

			[PreserveSig]
			int IsDirty();

			void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);

			void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);

			void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);

			void GetCurFile([Out][MarshalAs(UnmanagedType.LPWStr)] StringBuilder ppszFileName);
		}

		internal struct PropertyKey
		{
			public Guid fmtid;

			public uint pid;
		}

		[StructLayout(LayoutKind.Explicit)]
		internal struct PropVariant
		{
			[FieldOffset(0)]
			public ushort vt;

			[FieldOffset(8)]
			public nint pwszVal;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct POINT
		{
			public int X;

			public int Y;
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct MINMAXINFO
		{
			public POINT ptReserved;

			public POINT ptMaxSize;

			public POINT ptMaxPosition;

			public POINT ptMinTrackSize;

			public POINT ptMaxTrackSize;
		}

		[ComImport]
		[Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
		[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
		private interface ITaskbarList3
		{
			void HrInit();

			void AddTab(nint hwnd);

			void DeleteTab(nint hwnd);

			void ActivateTab(nint hwnd);

			void SetActiveAlt(nint hwnd);

			void MarkFullscreenWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool fFullscreen);

			void SetProgressValue(nint hwnd, ulong ullCompleted, ulong ullTotal);

			void SetProgressState(nint hwnd, int tbpFlags);

			void RegisterTab(nint hwndTab, nint hwndMDI);

			void UnregisterTab(nint hwndTab);

			void SetTabOrder(nint hwndTab, nint hwndInsertBefore);

			void SetTabActive(nint hwndTab, nint hwndMDI, uint dwReserved);

			void ThumbBarAddButtons(nint hwnd, uint cButtons, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] pButton);

			void ThumbBarUpdateButtons(nint hwnd, uint cButtons, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] pButton);

			void ThumbBarSetImageList(nint hwnd, nint himl);

			void SetOverlayIcon(nint hwnd, nint hIcon, [MarshalAs(UnmanagedType.LPWStr)] string pszDescription);

			void SetThumbnailTooltip(nint hwnd, [MarshalAs(UnmanagedType.LPWStr)] string pszTip);

			void SetThumbnailClip(nint hwnd, ref RECT prcClip);
		}

		[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
		private struct THUMBBUTTON
		{
			public uint dwMask;

			public uint iId;

			public uint iBitmap;

			public nint hIcon;

			[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
			public string szTip;

			public uint dwFlags;
		}

		private struct RECT
		{
			public int left;

			public int top;

			public int right;

			public int bottom;
		}

		[ComImport]
		[Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
		[ClassInterface(ClassInterfaceType.None)]
		private class TaskbarInstance
		{
		}





























































































		[GeneratedCode("Microsoft.UI.Xaml.Markup.Compiler", " 3.0.0.2608")]
		public List<Track> Library => _library;

		public static event Action GlobalClickOutside;

		private void CreateStartMenuShortcut()
		{
			try
			{
				string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
				string pszFileName = Path.Combine(folderPath, "Resona.lnk");
				IShellLink shellLink = (IShellLink)new ShellLink();
				string processPath = Environment.ProcessPath;
				shellLink.SetPath(processPath);
				shellLink.SetWorkingDirectory(Path.GetDirectoryName(processPath));
				shellLink.SetDescription("Resona");
				IPropertyStore propertyStore = (IPropertyStore)shellLink;
				PropertyKey key = new PropertyKey
				{
					fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
					pid = 5u
				};
				PropVariant propvar = new PropVariant
				{
					vt = 31,
					pwszVal = Marshal.StringToCoTaskMemUni("Resona")
				};
				propertyStore.SetValue(ref key, ref propvar);
				propertyStore.Commit();
				IPersistFile persistFile = (IPersistFile)shellLink;
				persistFile.Save(pszFileName, fRemember: false);
				Marshal.FreeCoTaskMem(propvar.pwszVal);
			}
			catch
			{
			}
		}

		private void InitTaskbarThumbnailButtons()
		{
			try
			{
				nint windowHandle = WindowNative.GetWindowHandle((object)this);
				ITaskbarList3 taskbarList = (ITaskbarList3)new TaskbarInstance();
				taskbarList.HrInit();
				nint iconForText = GetIconForText("\ue76b");
				nint iconForText2 = GetIconForText("\ue768");
				nint iconForText3 = GetIconForText("\ue769");
				nint iconForText4 = GetIconForText("\ue76c");
				_hIconPlay = iconForText2;
				_hIconPause = iconForText3;
				_thumbPrev = new THUMBBUTTON
				{
					dwMask = 15u,
					iId = 101u,
					hIcon = iconForText,
					szTip = "Précédent",
					dwFlags = 0u
				};
				_thumbPlay = new THUMBBUTTON
				{
					dwMask = 15u,
					iId = 100u,
					hIcon = iconForText2,
					szTip = "Lecture/Pause",
					dwFlags = 0u
				};
				_thumbNext = new THUMBBUTTON
				{
					dwMask = 15u,
					iId = 102u,
					hIcon = iconForText4,
					szTip = "Suivant",
					dwFlags = 0u
				};
				taskbarList.ThumbBarAddButtons(windowHandle, 3u, new THUMBBUTTON[3] { _thumbPrev, _thumbPlay, _thumbNext });
				_taskbar = taskbarList;
			}
			catch
			{
			}
		}

		// Icone de bouton de miniature : le glyphe est centre sur ses pixels REELLEMENT dessines (et non sur MeasureString,
		// qui ajoute des marges internes et decalait les icones). Pour le triangle "Lecture" on centre le centre de masse
		// (un triangle centre sur sa boite englobante parait trop a gauche) ; pour les autres glyphes, la boite englobante.
		private nint GetIconForText(string text)
		{
			try
			{
				bool useCentroid = text == "\ue768";

				// 1) Mesure : on dessine le glyphe sur un calque plus grand et on releve ses pixels non transparents.
				float inkX = 16f, inkY = 16f;
				using (System.Drawing.Bitmap probe = new System.Drawing.Bitmap(96, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
				{
					using (System.Drawing.Graphics pg = System.Drawing.Graphics.FromImage(probe))
					using (System.Drawing.Font probeFont = new System.Drawing.Font("Segoe MDL2 Assets", 16f))
					using (System.Drawing.SolidBrush probeBrush = new System.Drawing.SolidBrush(System.Drawing.Color.White))
					{
						pg.Clear(System.Drawing.Color.Transparent);
						pg.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
						pg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
						pg.DrawString(text, probeFont, probeBrush, 24f, 24f);
					}

					int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
					double sum = 0, sumX = 0, sumY = 0;
					for (int y = 0; y < probe.Height; y++)
					{
						for (int x = 0; x < probe.Width; x++)
						{
							int a = probe.GetPixel(x, y).A;
							if (a <= 8) continue;
							if (x < minX) minX = x;
							if (x > maxX) maxX = x;
							if (y < minY) minY = y;
							if (y > maxY) maxY = y;
							sum += a;
							sumX += a * (x + 0.5);
							sumY += a * (y + 0.5);
						}
					}
					if (maxX >= 0 && sum > 0)
					{
						if (useCentroid)
						{
							inkX = (float)(0.75 * (sumX / sum) + 0.25 * ((minX + maxX + 1) / 2.0));
							// En hauteur, la boite englobante reste la reference (le triangle est symetrique verticalement).
							inkY = (minY + maxY + 1) / 2f;
						}
						else
						{
							inkX = (minX + maxX + 1) / 2f;
							inkY = (minY + maxY + 1) / 2f;
						}
					}
					else
					{
						inkX = 32f;   // rien de dessine (police absente) : repli sur l'ancien centrage approximatif
						inkY = 32f;
					}
				}

				// 2) Dessin final : le glyphe etait dessine en (24, 24) sur le calque de mesure, son point de reference y etait (inkX, inkY),
				//    donc a (inkX - 24, inkY - 24) de son origine. On le dessine pour que ce point tombe au centre (16, 16) de l'icone 32 x 32.
				float drawX = 40f - inkX + (text == "\ue769" ? 1f : 0f);
				float drawY = 40f - inkY;

				using System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(32, 32);
				using System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap);
				graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
				graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
				using (System.Drawing.Font font = new System.Drawing.Font("Segoe MDL2 Assets", 16f))
				{
					using System.Drawing.SolidBrush brush = new System.Drawing.SolidBrush(System.Drawing.Color.White);
					graphics.DrawString(text, font, brush, drawX, drawY);
				}
				return bitmap.GetHicon();
			}
			catch
			{
				return IntPtr.Zero;
			}
		}

		[DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
		private static extern void RoGetActivationFactory([MarshalAs(UnmanagedType.HString)] string activatableClassId, [In] ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object factory);

		private void InitSMTC()
		{
			try
			{
				_smtcPlayer = new MediaPlayer();
				_smtcPlayer.CommandManager.IsEnabled = true;
				_smtcPlayer.CommandManager.PlayReceived += delegate(MediaPlaybackCommandManager s, MediaPlaybackCommandManagerPlayReceivedEventArgs e)
				{
					e.Handled = true;
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						PlayPauseButton_Click(null, null);
					});
				};
				_smtcPlayer.CommandManager.PauseReceived += delegate(MediaPlaybackCommandManager s, MediaPlaybackCommandManagerPauseReceivedEventArgs e)
				{
					e.Handled = true;
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						PlayPauseButton_Click(null, null);
					});
				};
				_smtcPlayer.CommandManager.NextReceived += delegate(MediaPlaybackCommandManager s, MediaPlaybackCommandManagerNextReceivedEventArgs e)
				{
					e.Handled = true;
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						NextButton_Click(null, null);
					});
				};
				_smtcPlayer.CommandManager.PreviousReceived += delegate(MediaPlaybackCommandManager s, MediaPlaybackCommandManagerPreviousReceivedEventArgs e)
				{
					e.Handled = true;
					((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)delegate
					{
						PrevButton_Click(null, null);
					});
				};
				_smtc = _smtcPlayer.SystemMediaTransportControls;
				_smtc.IsEnabled = true;
				_smtc.IsPlayEnabled = true;
				_smtc.IsPauseEnabled = true;
				_smtc.IsNextEnabled = true;
				_smtc.IsPreviousEnabled = true;
				InitTaskbarThumbnailButtons();
			}
			catch (Exception ex)
			{
				LogService.Write("SMTC", ex);
			}
		}

		private void UpdateTaskbarPlayPauseIcon(bool? forcePlaying = null)
		{
			try
			{
				if (_taskbar != null)
				{
					nint windowHandle = WindowNative.GetWindowHandle((object)this);
					if (forcePlaying ?? ((int)App.AudioEngine.State == 1))
					{
						_thumbPlay.hIcon = _hIconPause;
						_thumbPlay.szTip = "Pause";
					}
					else
					{
						_thumbPlay.hIcon = _hIconPlay;
						_thumbPlay.szTip = "Lecture";
					}
					_taskbar.ThumbBarUpdateButtons(windowHandle, 3u, new THUMBBUTTON[3] { _thumbPrev, _thumbPlay, _thumbNext });
				}
			}
			catch (Exception ex)
			{
				LogService.Write("Taskbar", ex);
			}
		}

		private Storyboard? _npExitStoryboard;

		// Fond "repos" de la barre du lecteur quand le debordement du gradient est desactive (null si debordement actif
		// ou pas encore calcule). En mode grosse cover, ce fond est retire pour laisser voir la cover floue.
		private Brush? _playerBarIdleBackground;

		private async void UpdateSMTCInfo(Track track, bool isPlaying)
		{
			try
			{
				if (_smtc == (SystemMediaTransportControls)null)
				{
					return;
				}
				SystemMediaTransportControls smtc = _smtc;
				smtc.PlaybackStatus = (MediaPlaybackStatus)(isPlaying ? 3 : 4);
				SystemMediaTransportControlsDisplayUpdater updater = smtc.DisplayUpdater;
				updater.Type = MediaPlaybackType.Music;
				updater.MusicProperties.Title = (string.IsNullOrEmpty(track.Title) ? "Unknown" : track.Title);
				updater.MusicProperties.Artist = (string.IsNullOrEmpty(track.Artist) ? "Unknown" : track.Artist);
				if (!string.IsNullOrEmpty(track.CoverArtPath) && File.Exists(track.CoverArtPath))
				{
					try
					{
						StorageFile sf = await StorageFile.GetFileFromPathAsync(track.CoverArtPath);
						updater.Thumbnail = RandomAccessStreamReference.CreateFromFile((IStorageFile)sf);
					}
					catch
					{
						updater.Thumbnail = null;
					}
				}
				else
				{
					updater.Thumbnail = null;
				}
				updater.Update();
			}
			catch
			{
			}
		}

		[DllImport("shell32.dll", CharSet = CharSet.Unicode)]
		public static extern int SetCurrentProcessExplicitAppUserModelID(string AppID);
	}
