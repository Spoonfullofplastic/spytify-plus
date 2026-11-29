using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EspionSpotify.Extensions;
using EspionSpotify.Native;
using EspionSpotify.Router;
using EspionSpotify.Spotify;
using NAudio.CoreAudioApi;

namespace EspionSpotify.AudioSessions
{
    public sealed class MainAudioSession : IMainAudioSession, IDisposable
    {
        private const int SLEEP_VALUE = 50;
        private const int NUMBER_OF_SAMPLES = 3;

        private readonly IProcessManager _processManager;
        private readonly IAudioRouter _audioRouter;
        private readonly AudioLoopback _audioLoopback;

        private readonly int? _spytifyProcessId;
        private int? _spotifyAudioSessionProcessId;
        
        private bool _disposed;
        private CancellationTokenSource _cancellationTokenSource;
        private ICollection<int> _spotifyProcessesIds = new List<int>();
        
        internal MainAudioSession(string audioEndPointDeviceID) :
            this(audioEndPointDeviceID, new ProcessManager(), new AudioRouter(DataFlow.Render))
        {
        }

        private MainAudioSession(string audioEndPointDeviceID, IProcessManager processManager, IAudioRouter audioRouter)
        {
            _processManager = processManager;
            _spytifyProcessId = _processManager.GetCurrentProcess()?.Id;
            
            _audioRouter = audioRouter;
            _cancellationTokenSource = new CancellationTokenSource();
            
            AudioMMDevices = new MMDeviceEnumerator();
            AudioMMDevicesManager = new AudioMMDevicesManager(AudioMMDevices, audioEndPointDeviceID);

            _audioLoopback = new AudioLoopback(AudioMMDevicesManager.AudioEndPointDevice,
                AudioMMDevicesManager.AudioMMDevices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia));

            AudioMMDevices.RegisterEndpointNotificationCallback(AudioMMDevicesManager);
        }

        private SessionCollection GetSessionsAudioEndPointDevice =>
            AudioMMDevicesManager.GetAudioEndPointDeviceSessions;

        public MMDeviceEnumerator AudioMMDevices { get; private set; }
        public AudioMMDevicesManager AudioMMDevicesManager { get; }

        public int AudioDeviceVolume =>
            (int) ((AudioMMDevicesManager.AudioEndPointDevice?.AudioEndpointVolume?.MasterVolumeLevelScalar ?? 0f) *
                   100);

        public bool IsAudioEndPointDeviceIndexAvailable =>
            AudioMMDevicesManager.AudioEndPointDeviceNames.IncludesKey(AudioMMDevicesManager.AudioEndPointDeviceID);

        public ICollection<AudioSessionControl> SpotifyAudioSessionControls { get; private set; } =
            new List<AudioSessionControl>();

        public void ClearSpotifyAudioSessionControls()
        {
            SpotifyAudioSessionControls = new List<AudioSessionControl>();
        }

        public void SetSpotifyProcesses()
        {
            _spotifyProcessesIds = SpotifyProcess.GetSpotifyProcesses(_processManager).Select(x => x.Id).ToList();
        }

        public void RouteSpotifyAudioSessions(bool canRedirectPlayback)
        {
            foreach (var spotifyProcessesId in _spotifyProcessesIds)
            {
                _audioRouter.SetDefaultEndPoint(
                    AudioMMDevicesManager.AudioEndPointDeviceID,
                    spotifyProcessesId);
            }

            if (canRedirectPlayback)
            {
                // The recording session claims the loopback for its lifetime (starting one only if
                // it isn't already running, e.g. from the persistent Spotify-cable service).
                _sessionOwnsLoopback = true;
                if (!_audioLoopback.Running)
                    Task.Run(() => _audioLoopback.Run(_cancellationTokenSource));
            }
        }

        public void UnrouteSpotifyAudioSessions()
        {
            // Release the recording session's claim on the loopback. It only actually stops if the
            // persistent Spotify-cable service is not still holding it (in which case Spotify keeps
            // living on the secondary endpoint and the service re-pins it on the next tick).
            var serviceStillActive = _persistentOwnsLoopback;
            _sessionOwnsLoopback = false;
            if (!serviceStillActive) _audioLoopback.Running = false;

            // Only clear the per-app endpoint when nothing else is pinning Spotify to the endpoint;
            // otherwise the service will just re-pin it on its next tick anyway.
            if (!serviceStillActive) _audioRouter.ResetDefaultEndpoints();
        }

        // --- Persistent "Spotify lives on the secondary cable" mode -------------------------------
        // The loopback can be owned by up to two components at once: the recording session
        // (_sessionOwnsLoopback) and the persistent Spotify-cable service (_persistentOwnsLoopback).
        // It keeps running while any owner holds it, and stops only when the last owner releases it.
        // This lets Spotify stay on the secondary endpoint (looped back to the default device) for as
        // long as the user wants, independently of whether a recording is in progress.
        private readonly CancellationTokenSource _persistentLoopbackTokenSource = new CancellationTokenSource();
        private bool _persistentOwnsLoopback;
        private bool _sessionOwnsLoopback;

        public bool PersistentLoopbackOwnedByService => _persistentOwnsLoopback;

        /// <summary>
        /// Idempotently keeps all Spotify processes routed to the endpoint and the cable->default
        /// loopback playing. Intended to be called periodically by the persistent Spotify-cable
        /// service; a no-op once the loopback is already running.
        /// </summary>
        public void EnsurePlaybackLoopback()
        {
            if (AudioMMDevicesManager?.AudioEndPointDevice == null) return;
            try
            {
                SetSpotifyProcesses();
                RouteSpotifyAudioSessions(canRedirectPlayback: false);
                _persistentOwnsLoopback = true;
                if (!_audioLoopback.Running)
                    Task.Run(() => _audioLoopback.Run(_persistentLoopbackTokenSource));
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
            }
        }

        /// <summary>
        /// Releases the service's claim on the loopback and, if no one else is holding it, stops it
        /// and clears Spotify's per-app endpoint so Spotify snaps back to the Windows default endpoint.
        /// </summary>
        public void StopPersistentLoopback()
        {
            _persistentOwnsLoopback = false;
            if (!_sessionOwnsLoopback)
            {
                _audioLoopback.Running = false;
                try { _persistentLoopbackTokenSource.Cancel(); } catch { /* ignored */ }
            }
            _audioRouter.ResetDefaultEndpoints();
        }

        public void SetAudioDeviceVolume(int volume)
        {
            if (AudioMMDevicesManager.AudioEndPointDevice == null) return;
            if (AudioMMDevicesManager.VolumeNotificationEmitted)
            {
                AudioMMDevicesManager.VolumeNotificationEmitted = false;
                return;
            }

            if (float.TryParse(volume.ToString(), out var fNewVolume))
                AudioMMDevicesManager.AudioEndPointDevice.AudioEndpointVolume.MasterVolumeLevelScalar =
                    fNewVolume / 100;
        }

        public async Task SleepWhileTheSongEnds()
        {
            for (var times = 1000;
                 await IsSpotifyCurrentlyPlaying() && times > 0;
                 times -= SLEEP_VALUE * NUMBER_OF_SAMPLES) await Task.Delay(SLEEP_VALUE);
        }

        #region AudioSession Spotify Playing

        public async Task<bool> IsSpotifyCurrentlyPlaying()
        {
            var samples = new List<double>();

            for (var sample = 0; sample < NUMBER_OF_SAMPLES; sample++)
            {
                var spotifySoundValue = 0.0;
                await Task.Delay(SLEEP_VALUE);

                var spotifyAudioSessionControls =
                    new List<AudioSessionControl>(SpotifyAudioSessionControls).AsReadOnly();
                foreach (var audioSession in spotifyAudioSessionControls)
                {
                    var soundValue = Math.Round(audioSession.AudioMeterInformation.MasterPeakValue * 100.0, 1);
                    if (soundValue == 0.0) continue;

                    spotifySoundValue = soundValue;
                }

                samples.Add(spotifySoundValue);
            }

            return samples.DefaultIfEmpty().Average() > 1.0;
        }

        #endregion AudioSession Spotify Playing

        #region AudioSession Spotify Muter

        public void SetSpotifyToMute(bool mute)
        {
            var spotifyAudioSessionControlsLocked =
                new List<AudioSessionControl>(SpotifyAudioSessionControls).AsReadOnly();
            foreach (var audioSession in spotifyAudioSessionControlsLocked) audioSession.SimpleAudioVolume.Mute = mute;
        }

        #endregion AudioSession Spotify Muter

        #region AudioSession Wait Spotify

        public async Task<bool> WaitSpotifyAudioSessionToStart(bool running)
        {
            if (_spotifyProcessesIds.Count == 0) return false;

            return await IsSpotifyPlayingOutsideDefaultAudioEndPoint(running);
        }

        #endregion AudioSession Wait Spotify

        #region AudioSession App Muter

        public void SetSpotifyVolumeToHighAndOthersToMute(bool mute)
        {
            var sessionAudioEndPointDeviceLocked = GetSessionsAudioEndPointDevice;

            if (sessionAudioEndPointDeviceLocked == null) return;
            lock (sessionAudioEndPointDeviceLocked)
            {
                for (var i = 0; i < sessionAudioEndPointDeviceLocked.Count; i++)
                {
                    var currentAudioSessionControl = sessionAudioEndPointDeviceLocked[i];
                    var currentProcessId = (int) currentAudioSessionControl.GetProcessID;

                    if (currentProcessId.Equals(_spytifyProcessId))
                    {
                        if (Math.Abs(currentAudioSessionControl.SimpleAudioVolume.Volume - 1) == 0) continue;
                        currentAudioSessionControl.SimpleAudioVolume.Volume = 1;
                    }
                    else if (IsSpotifyAudioSessionControl(currentProcessId))
                    {
                        if (currentAudioSessionControl.SimpleAudioVolume.Volume < 1)
                            currentAudioSessionControl.SimpleAudioVolume.Volume = 1;
                    }
                    else if (!currentAudioSessionControl.SimpleAudioVolume.Mute.Equals(mute))
                    {
                        currentAudioSessionControl.SimpleAudioVolume.Mute = mute;
                    }
                }
            }
        }

        #endregion AudioSession App Muter

        public void Dispose()
        {
            Dispose(true);

            GC.SuppressFinalize(this);
        }

        #region AudioSession Spotify outside of endpoint

        private async Task<bool> IsSpotifyPlayingOutsideDefaultAudioEndPoint(bool running)
        {
            await SetSpotifyAudioSessionsAndProcessId(running);
            
            var sessionAudioEndPointDeviceLocked = GetSessionsAudioEndPointDevice;
            lock (sessionAudioEndPointDeviceLocked)
            {
                for (var i = 0; i < sessionAudioEndPointDeviceLocked.Count; i++)
                {
                    var currentAudioSessionControl = sessionAudioEndPointDeviceLocked[i];
                    var currentProcessId = (int) currentAudioSessionControl.GetProcessID;
                    if (!IsSpotifyAudioSessionControl(currentProcessId)) continue;

                    return true;
                }
            }

            return false;
        }
        
        private async Task SetSpotifyAudioSessionsAndProcessId(bool running)
        {
            _spotifyAudioSessionProcessId = null;

            while (running && _spotifyAudioSessionProcessId == null && _spotifyProcessesIds.Any())
            {
                var sessionsAudioEndPointDevices = AudioMMDevices
                    .EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
                    .Select(x => x.AudioSessionManager.Sessions)
                    .ToList();

                lock (sessionsAudioEndPointDevices)
                {
                    foreach (var sessionAudioEndPointDevice in sessionsAudioEndPointDevices)
                    {
                        for (var i = 0; i < sessionAudioEndPointDevice.Count; i++)
                        {
                            var currentAudioSessionControl = sessionAudioEndPointDevice[i];
                            var currentProcessId = (int) currentAudioSessionControl.GetProcessID;
                            if (!IsSpotifyAudioSessionControl(currentProcessId)) continue;
                            if (!SpotifyAudioSessionControls.Contains(currentAudioSessionControl))
                            {
                                SpotifyAudioSessionControls.Add(currentAudioSessionControl);
                            }
                            _spotifyAudioSessionProcessId = currentProcessId;
                            break;
                        }

                        if (_spotifyAudioSessionProcessId.HasValue) break;
                    }
                }

                await Task.Delay(300);

                _spotifyProcessesIds = SpotifyProcess.GetSpotifyProcesses(_processManager).Select(x => x.Id).ToList();
            }
        }

        #endregion AudioSession Spotify outside of endpoint

        private bool IsSpotifyAudioSessionControl(int processId)
        {
            return _spotifyProcessesIds.Any(x => x == processId);
        }

        private void Dispose(bool disposing)
        {
            if (_disposed) return;

            if (disposing)
            {
                SetSpotifyVolumeToHighAndOthersToMute(false);
                AudioMMDevices.UnregisterEndpointNotificationCallback(AudioMMDevicesManager);
                AudioMMDevices.Dispose();
                AudioMMDevices = null;
                _audioLoopback.Dispose();
                _cancellationTokenSource.Cancel();
            }

            _disposed = true;
        }
    }
}