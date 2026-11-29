using System;
using System.Threading;
using EspionSpotify.AudioSessions;

namespace EspionSpotify.AudioSessions
{
    /// <summary>
    /// Keeps Spotify's audio pinned to a secondary "cable" endpoint (and the cable looped back out
    /// to the default render device) for as long as it is enabled, independent of the recording
    /// lifecycle. This lets the user keep Spotify on the virtual audio driver while everything else
    /// (YouTube, games, other apps) continues playing through the normal default device.
    ///
    /// The per-application endpoint override is OS-level and persists until cleared, and newly
    /// launched Spotify processes are not automatically pinned, so we re-assert the routing on a
    /// short timer: <see cref="IMainAudioSession.EnsurePlaybackLoopback"/> re-scans the running
    /// Spotify processes, re-pins each to the endpoint, and keeps the loopback playing.
    /// </summary>
    public sealed class SpotifyCableService : IDisposable
    {
        private const int TICK_MS = 1500;
        private readonly IMainAudioSession _audioSession;
        private readonly Timer _timer;
        private bool _enabled;
        private bool _disposed;

        public SpotifyCableService(IMainAudioSession audioSession)
        {
            _audioSession = audioSession;
            _timer = new Timer(_ => TickSafe(), null, TICK_MS, TICK_MS);
        }

        public bool Enabled => _enabled;

        /// <summary>Starts (or stops) the persistent Spotify-on-cable behaviour.</summary>
        public void SetEnabled(bool enabled)
        {
            if (_disposed) return;
            _enabled = enabled;
            if (enabled)
            {
                TickSafe();
            }
            else
            {
                // Revert: stop the loopback we own and clear Spotify's per-app endpoint so it snaps
                // back to the Windows default device (whatever the user has selected).
                _audioSession.StopPersistentLoopback();
            }
        }

        private void TickSafe()
        {
            if (!_enabled || _disposed) return;

            try
            {
                // Only act when the configured endpoint is a real, active secondary device (not the
                // default render endpoint). If the user hasn't picked a cable, there is nothing to do.
                if (_audioSession.AudioMMDevicesManager?.AudioEndPointDevice == null) return;
                if (!_audioSession.IsAudioEndPointDeviceIndexAvailable) return;

                _audioSession.EnsurePlaybackLoopback();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"SpotifyCableService: {ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _timer.Dispose(); } catch { /* ignored */ }
            if (_enabled)
            {
                try { _audioSession.StopPersistentLoopback(); } catch { /* ignored */ }
            }
        }
    }
}
