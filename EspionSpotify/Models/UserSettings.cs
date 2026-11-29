using System;
using EspionSpotify.Enums;

namespace EspionSpotify.Models
{
    public class UserSettings
    {
        public string OutputPath { get; set; }
        public Bitrate Bitrate { get; set; }
        public MediaFormat MediaFormat { get; set; }
        public int MinimumRecordedLengthSeconds { get; set; }
        public bool VerifyRecordingLength { get; set; }
        public bool AnalyzeRecordings { get; set; }
        // When on, a capture whose source is a lossy stream (not full-band lossless) is encoded to a
        // matching lossy format (MP3 at the detected bitrate) instead of being re-boxed in a lossless
        // container, and its [FLAC] folder label / extension are renamed to the real format.
        public bool PreserveLossySources { get; set; }
        public bool GroupByFoldersEnabled { get; set; }
        public string TrackTitleSeparator { get; set; } = " ";

        // Opt-in custom path templates. When enabled (and a file template is set) these override the
        // folder/naming toggles above for normal tracks; ads and unknown tracks keep the classic path.
        public bool PathTemplateEnabled { get; set; }
        public string FolderTemplate { get; set; } = "";
        public string FileTemplate { get; set; } = "";
        public bool OrderNumberInMediaTagEnabled { get; set; }
        public bool OrderNumberInfrontOfFileEnabled { get; set; }
        public bool AlbumTrackNumberInfrontOfFileEnabled { get; set; }
        public bool ListenToSpotifyPlaybackEnabled { get; set; }
        public bool ForceSpotifyToSkipEnabled { get; set; }
        public bool MuteAdsEnabled { get; set; }
        public bool SkipSpotifyDjEnabled { get; set; }
        public bool MinimizeToSystemTrayEnabled { get; set; }
        public bool RecordEverythingEnabled { get; set; }
        public bool RecordAdsEnabled { get; set; }
        public bool ExtraTitleToSubtitleEnabled { get; set; }
        public bool WriteExtendedTags { get; set; }
        public bool SaveCoverFile { get; set; }
        public bool ExportPlaylist { get; set; }

        // Preferred embedded cover-art size. 640 keeps Spotify's own art (its API cap); larger sizes
        // pull a high-res cover from the iTunes artwork API, falling back to Spotify's 640.
        public int CoverArtSize { get; set; } = 640;
        public int InternalOrderNumber { get; set; } = 1;
        public RecordRecordingsStatus RecordRecordingsStatus { get; set; }
        public string AudioEndPointDeviceID { get; set; }
        public string RecordingTimer { get; set; }
        public string SpotifyAPIClientId { get; set; }
        public string SpotifyAPISecretId { get; set; }
        public string SpotifyAPIRedirectURL { get; set; }
        public bool UpdateRecordingsID3TagsEnabled { get; set; }
        public string OrderNumberMask { get; set; } = "000";
        public int OrderNumberMax => Convert.ToInt32(OrderNumberMask.Replace('0', '9'));

        public bool HasRecordingTimerEnabled => !string.IsNullOrEmpty(RecordingTimer) && RecordingTimer.Length == 6 &&
                                                RecordingTimer != "000000";

        public double RecordingTimerMilliseconds =>
            HasRecordingTimerEnabled
                ? new TimeSpan(
                    int.Parse(RecordingTimer.Substring(0, 2)),
                    int.Parse(RecordingTimer.Substring(2, 2)),
                    int.Parse(RecordingTimer.Substring(4, 2))).TotalMilliseconds
                : 0.0;

        public bool HasOrderNumberEnabled => OrderNumberInfrontOfFileEnabled || OrderNumberInMediaTagEnabled;

        public int? OrderNumberAsTag => OrderNumberInMediaTagEnabled ? (int?) InternalOrderNumber : null;

        public int? OrderNumberAsFile => OrderNumberInfrontOfFileEnabled
            ? (int?) Math.Min(InternalOrderNumber, OrderNumberMax)
            : null;

        public bool IsSpotifyAPISet => !string.IsNullOrWhiteSpace(SpotifyAPIClientId) &&
                                       !string.IsNullOrWhiteSpace(SpotifyAPISecretId);
    }
}