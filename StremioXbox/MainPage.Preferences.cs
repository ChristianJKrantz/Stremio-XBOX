using System;
using StremioXbox.Core;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace StremioXbox
{
    public sealed partial class MainPage
    {
        // Controller navigation highlights custom rows without moving WebView focus.
        private void Announce(TextBlock source, string text, string activity)
        {
            try
            {
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(source);
                peer?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                    AutomationNotificationProcessing.MostRecent, text, activity);
            }
            catch (Exception ex)
            {
                Log("warn", "Accessibility notification failed: " + ex.GetType().Name);
            }
        }

        private static readonly string[] PreferenceNames =
        {
            "Interface size", "D-pad seek", "Hide controls after", "External subtitles", "Playback statistics", "Motion", "Match frame rate"
        };
        private static readonly string[] PreferenceHints =
        {
            "Adjust poster and text size while browsing. The native player stays full screen.",
            "Choose how far a single left or right press moves. LB and RB always jump 10 seconds.",
            "Set how long the progress bar stays visible during playback. It stays on while paused.",
            "Load subtitles from streams and add-ons on the next video. Embedded tracks are always available.",
            "Show video format, average bitrate and available buffer with the playback controls.",
            "Follow the system animation setting or reduce scrolling, poster zoom and overlay transitions.",
            "Match the TV refresh rate to the video. Turn off to prefer the current rate and reduce screen blanking at playback start."
        };
        private static readonly int[] SeekSteps = { 5, 10, 15, 30 };
        private static readonly int[] ControlTimes = { 2, 4, 6, 8, 10 };
        private int _preferenceIndex;
        private int _seekStep = ReadSetting("seekStep", 10);
        private int _controlsSeconds = ReadSetting("controlsSeconds", 4);
        private bool _showStats = ReadSetting("showStats", false);
        private string _videoSummary;
        private bool _reduceMotion = ReadSetting("reduceMotion", false);
        private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new Windows.UI.ViewManagement.UISettings();
        private bool _motionOff;

        private void ApplyMotion()
        {
            _motionOff = _reduceMotion || !_uiSettings.AnimationsEnabled;
            SetUpFades();
            SendConfigToPage();
        }

        private string PreferenceValue(int index)
        {
            switch (index)
            {
                case 0: return Math.Round(_pageZoom * 100) + "%";
                case 1: return _seekStep + " s";
                case 2: return _controlsSeconds + " s";
                case 3: return _attachSubtitles ? "On" : "Off";
                case 4: return _showStats ? "On" : "Off";
                case 5: return _reduceMotion ? "Reduced" : "System";
                default: return _displayModes.MatchRefreshRate ? "On" : "Off";
            }
        }

        private static T NextOption<T>(T[] choices, T current, int direction)
        {
            var index = Array.IndexOf(choices, current);
            return choices[(index + direction + choices.Length) % choices.Length];
        }

        private void HandlePreferenceButton(PadButton button)
        {
            var previous = _preferenceIndex;
            if (button == PadButton.Y || button == PadButton.View)
            {
                Preferences.Visibility = Visibility.Collapsed;
                return;
            }

            if (button == PadButton.Up || button == PadButton.Down)
            {
                var next = _preferenceIndex + (button == PadButton.Down ? 1 : -1);
                if (next < 0 || next >= PreferenceNames.Length) return;
                _preferenceIndex = next;
            }
            else if (button == PadButton.Left || button == PadButton.Right || button == PadButton.A)
            {
                var direction = button == PadButton.Left ? -1 : 1;
                switch (_preferenceIndex)
                {
                    case 0:
                        _pageZoom = NextOption(ZoomSteps, _pageZoom, direction);
                        SaveSetting("pageZoom", _pageZoom);
                        _ = ApplyZoomAsync();
                        break;
                    case 1:
                        _seekStep = NextOption(SeekSteps, _seekStep, direction);
                        SaveSetting("seekStep", _seekStep);
                        break;
                    case 2:
                        _controlsSeconds = NextOption(ControlTimes, _controlsSeconds, direction);
                        SaveSetting("controlsSeconds", _controlsSeconds);
                        break;
                    case 3:
                        _attachSubtitles = !_attachSubtitles;
                        SaveSetting("externalSubtitles", _attachSubtitles);
                        SendConfigToPage();
                        break;
                    case 4:
                        _showStats = !_showStats;
                        SaveSetting("showStats", _showStats);
                        break;
                    case 5:
                        _reduceMotion = !_reduceMotion;
                        SaveSetting("reduceMotion", _reduceMotion);
                        ApplyMotion();
                        break;
                    case 6:
                        _displayModes.MatchRefreshRate = !_displayModes.MatchRefreshRate;
                        SaveSetting("matchRefreshRate", _displayModes.MatchRefreshRate);
                        break;
                }

                UpdateDebugHeader();
            }
            else
            {
                return;
            }

            RenderPreferences(previous);
        }

        private void RenderPreferences(int previous = -1)
        {
            var rows = PreferenceRows.Children;
            var initialize = rows.Count != PreferenceNames.Length;
            if (initialize) rows.Clear();
            PreferenceHelp.Text = PreferenceHints[_preferenceIndex];
            for (var i = 0; i < PreferenceNames.Length; i++)
            {
                var selected = i == _preferenceIndex;
                if (!initialize && previous >= 0 && !selected && i != previous) continue;
                var row = new Grid();
                var brush = new SolidColorBrush(selected ? Colors.White : Color.FromArgb(255, 215, 211, 230));
                row.Children.Add(new TextBlock { Text = PreferenceNames[i], Foreground = brush, FontSize = 24 });
                row.Children.Add(new TextBlock
                {
                    Text = PreferenceValue(i),
                    Foreground = brush,
                    FontSize = 24,
                    HorizontalAlignment = HorizontalAlignment.Right
                });
                var border = new Border
                {
                    Background = new SolidColorBrush(selected ? Color.FromArgb(255, 92, 62, 190) : Color.FromArgb(255, 37, 35, 52)),
                    BorderBrush = new SolidColorBrush(selected ? Colors.White : Colors.Transparent),
                    BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(0, 4, 0, 4),
                    Padding = new Thickness(20, 16, 20, 16),
                    Child = row
                };
                if (initialize) rows.Add(border);
                else rows[i] = border;
            }

            Announce(PreferenceHelp, PreferenceNames[_preferenceIndex] + ", " + PreferenceValue(_preferenceIndex) +
                ". " + (_preferenceIndex + 1) + " of " + PreferenceNames.Length + ". " + PreferenceHelp.Text, "Settings");
        }
    }
}
