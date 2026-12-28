using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace VTuber
{
    public enum PrivacyPage { Camera, Microphone, Files }

    // Everything outside tracking and video output that differs between operating systems.
    public static class Platform
    {
        // Text shown on screen writes the home folder as "~" so that a screenshot or a stream does not show the user name.
        public static string ShortPath(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/', '\\');
            if (home.Length < 2) return text;
            var sb = new System.Text.StringBuilder(text.Length);
            int i = 0;
            while (true)
            {
                int at = text.IndexOf(home, i, StringComparison.OrdinalIgnoreCase);
                bool whole = at >= 0 && (at + home.Length == text.Length || text[at + home.Length] == '/' || text[at + home.Length] == '\\');
                if (at < 0) break;
                sb.Append(text, i, at - i).Append(whole ? "~" : text.Substring(at, home.Length));
                i = at + home.Length;
            }
            return sb.Append(text, i, text.Length - i).ToString();
        }

#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
        public const string OpenShortcut = "⌘O";
        // The OBS source that receives the transparent picture.
        public const string ObsSourceName = "Syphon Client";
        // Pixel density at which the settings panel is drawn at its normal size.
        public const float NormalDpi = 144f;
        public static readonly string[] JapaneseFonts = { "Hiragino Sans", "Hiragino Kaku Gothic ProN", "Helvetica Neue" };
        public const string PrivacyHelp = "映像や音声が来ないときは、システム設定 → プライバシーとセキュリティ → カメラ／マイク で、このアプリを許可してください。";
        public const string FileAccessHelp = "⌘O でファイルを選び直すか、システム設定 → プライバシーとセキュリティ → ファイルとフォルダ で「VTuber Avatar」の「書類」フォルダをオンにしてください";
        public const string FileAccessWait = "VRMファイルを読む許可を macOS に求めています。表示されたダイアログで「許可」を押してください（ダイアログが見つからない場合は ⌘O でファイルを選び直せます）";
        public static bool ShortcutKeyHeld => Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);

        // The player starts in the folder that holds the app. If that is inside Documents/Desktop/Downloads, Apple Vision's
        // model loader (which reads the working directory) waits on the folder privacy prompt and tracking never starts.
        public static void PrepareWorkingDirectory()
        {
            System.IO.Directory.CreateDirectory(Application.persistentDataPath);
            System.IO.Directory.SetCurrentDirectory(Application.persistentDataPath);
        }

        // Keeps the system from slowing the app down while another app (OBS, a game) is in front.
        public static void KeepFullSpeedInBackground() => Tracking.NativeFace.VT_BeginLatencyCriticalActivity();

        public static void RequestCameraAndMicrophone() => Tracking.NativeFace.VT_RequestCameraAndMicrophone();

        // Returns null when the user cancels.
        public static Task<string> PickFile(string title, string extension) => Task.FromResult(Tracking.NativeFace.OpenFileDialog(title, extension));

        public static void OpenPrivacySettings(PrivacyPage page) => Application.OpenURL(
            "x-apple.systempreferences:com.apple.preference.security?" + page switch
            {
                PrivacyPage.Camera => "Privacy_Camera",
                PrivacyPage.Microphone => "Privacy_Microphone",
                _ => "Privacy_FilesAndFolders",
            });

#elif UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
        public const string OpenShortcut = "Ctrl+O";
        public const string ObsSourceName = "Spout2 Capture";
        public const float NormalDpi = 96f;
        public static readonly string[] JapaneseFonts = { "Yu Gothic UI", "Meiryo UI", "Meiryo", "MS UI Gothic" };
        public const string PrivacyHelp = "映像や音声が来ないときは、Windows の設定 → プライバシーとセキュリティ → カメラ／マイク で、「デスクトップ アプリがカメラ（マイク）にアクセスできるようにする」をオンにしてください。";
        public const string FileAccessHelp = "Ctrl+O でファイルを選び直すか、ファイルの場所を変えてください";
        public const string FileAccessWait = "VRMファイルの読み込みを待っています…";
        public static bool ShortcutKeyHeld => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        public static void PrepareWorkingDirectory() { }

        public static void KeepFullSpeedInBackground()
        {
            // Keep the PC awake while the app runs, and opt out of the slower "efficiency mode" for windows that are covered.
            SetThreadExecutionState(EsContinuous | EsSystemRequired);
            var state = new PowerThrottlingState { Version = 1, ControlMask = ThrottleExecutionSpeed, StateMask = 0 };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
            // Known since Windows 11 only; older versions refuse the whole call, so it is made separately.
            state.ControlMask |= IgnoreTimerResolution;
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
        }

        // Windows has no prompt for desktop apps; the camera simply delivers nothing while access is off.
        public static void RequestCameraAndMicrophone() { }

        // The dialog runs on a thread of its own, so tracking and the output to OBS continue while it is open.
        public static Task<string> PickFile(string title, string extension)
        {
            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            IntPtr owner = GetActiveWindow();
            var thread = new Thread(() =>
            {
                try { result.SetResult(ShowOpenDialog(owner, title, extension)); }
                catch (Exception e) { result.SetException(e); }
            }) { IsBackground = true, Name = "File dialog" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        public static void OpenPrivacySettings(PrivacyPage page) => Application.OpenURL(page switch
        {
            PrivacyPage.Camera => "ms-settings:privacy-webcam",
            PrivacyPage.Microphone => "ms-settings:privacy-microphone",
            _ => "ms-settings:privacy",
        });

        static string ShowOpenDialog(IntPtr owner, string title, string extension)
        {
            const int capacity = 32768;
            IntPtr buffer = Marshal.AllocHGlobal(capacity * sizeof(char));
            try
            {
                Marshal.WriteInt16(buffer, 0);
                var dialog = new OpenFileName
                {
                    StructSize = Marshal.SizeOf<OpenFileName>(),
                    Owner = owner,
                    Filter = $"{extension.ToUpperInvariant()} (*.{extension})\0*.{extension}\0\0",
                    FilterIndex = 1,
                    File = buffer,
                    MaxFile = capacity,
                    Title = title,
                    DefaultExtension = extension,
                    Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir | OfnHideReadOnly,
                };
                if (GetOpenFileName(ref dialog)) return Marshal.PtrToStringUni(buffer);
                int error = CommDlgExtendedError();
                if (error != 0) throw new InvalidOperationException("comdlg32 0x" + error.ToString("X"));
                return null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        const uint EsContinuous = 0x80000000, EsSystemRequired = 0x00000001;
        const int ProcessPowerThrottling = 4;
        const uint ThrottleExecutionSpeed = 0x1, IgnoreTimerResolution = 0x4;
        const int OfnExplorer = 0x00080000, OfnFileMustExist = 0x00001000, OfnPathMustExist = 0x00000800, OfnNoChangeDir = 0x00000008, OfnHideReadOnly = 0x00000004;

        [StructLayout(LayoutKind.Sequential)]
        struct PowerThrottlingState
        {
            public uint Version, ControlMask, StateMask;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OpenFileName
        {
            public int StructSize;
            public IntPtr Owner, Instance;
            public string Filter;
            public IntPtr CustomFilter;
            public int MaxCustomFilter, FilterIndex;
            public IntPtr File;
            public int MaxFile;
            public IntPtr FileTitle;
            public int MaxFileTitle;
            public string InitialDirectory, Title;
            public int Flags;
            public short FileOffset, FileExtension;
            public string DefaultExtension;
            public IntPtr CustomData, Hook;
            public string TemplateName;
            public IntPtr Reserved;
            public int ReservedValue, FlagsEx;
        }

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessInformation(IntPtr process, int kind, ref PowerThrottlingState info, int size);
        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetOpenFileNameW")] static extern bool GetOpenFileName(ref OpenFileName dialog);
        [DllImport("comdlg32.dll")] static extern int CommDlgExtendedError();

#else
        public const string OpenShortcut = "Ctrl+O";
        public const string ObsSourceName = "";
        public const float NormalDpi = 144f;
        public static readonly string[] JapaneseFonts = { "Noto Sans CJK JP", "sans-serif" };
        public const string PrivacyHelp = "映像や音声が来ないときは、端末の設定でこのアプリにカメラとマイクを許可してください。";
        public const string FileAccessHelp = "ファイルを選び直してください";
        public const string FileAccessWait = "VRMファイルの読み込みを待っています…";
        public static bool ShortcutKeyHeld => Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
        public static void PrepareWorkingDirectory() { }
        public static void KeepFullSpeedInBackground() { }
        public static void RequestCameraAndMicrophone() { }
        public static Task<string> PickFile(string title, string extension) =>
            Task.FromException<string>(new PlatformNotSupportedException("この端末ではまだ使えません"));
        public static void OpenPrivacySettings(PrivacyPage page) { }
#endif
    }
}
