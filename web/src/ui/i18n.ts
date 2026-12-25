import type { NoticeKey } from '../app/app';
import type { Language, RangeKey } from '../app/settings';
import type { VrmProblem } from '../avatar/loadVrm';
import type { MediaProblem } from '../tracking/camera';

const ja = {
  title: 'VTuber Avatar',
  lead: 'カメラに映ったあなたの動きで、3D アバターがリアルタイムに動きます。',
  privacy: '映像・音声・VRM ファイルは、すべてこのブラウザの中だけで処理します。どこにも送信しません。',
  start: 'カメラを使って始める',
  starting: 'カメラの許可を待っています…',
  retry: 'もう一度試す',
  later: 'カメラなしで見る',
  micToo: 'マイクも使う（声で口を動かす）',
  loadingModel: 'アバターを読み込んでいます',
  loadingEngine: '認識の準備をしています',
  engineNote: '初回だけ約 30 MB をダウンロードします',
  hideUi: '表示を隠す',
  showUi: '操作を表示',
  hideUiHint: 'H キーか画面のクリックで戻ります',
  settings: '設定',
  close: '閉じる',
  calibrate: '正面を登録',
  cameraOn: 'カメラを開始',
  cameraOff: 'カメラを停止',
  dropHere: 'ここに VRM を落とすと開きます',
  dropNote: 'ファイルはこのブラウザの中だけで開きます',

  tabAvatar: 'アバター', tabTracking: '顔・カメラ', tabBody: '体・手', tabMouth: '口・マイク', tabLook: '背景・見た目', tabOther: 'その他',

  secModel: 'モデル', openVrm: 'VRM ファイルを開く', modelNote: 'VRM 0.x と 1.0 に対応しています。画面へのドラッグ＆ドロップでも開けます。',
  modelPrivacy: 'ファイルはこのブラウザの中だけで開き、どこにも送信しません。次回のために、このブラウザの保存領域にだけ覚えておきます。',
  forgetVrm: '保存した VRM を消す', samples: '最初から入っているモデル', license: 'VRM Public License 1.0',
  secEmotion: '表情（キー 1〜6）', emotions: ['通常', '喜', '怒', '哀', '楽', '驚'],
  secPose: '姿勢',

  secCamera: 'カメラ', camera: '使うカメラ', defaultDevice: '自動', resolution: '解像度', mirror: '鏡のように動かす（ミラー）',
  showPreview: 'カメラ映像を表示', showPoints: '認識した点を重ねる',
  secCalibration: 'キャリブレーション', calibrateNote: 'カメラの正面で、自然な表情のまま押してください（キー C）。カメラの位置を変えたら登録し直してください。',
  clear: '登録を消す', calibrated: '登録済み', notCalibrated: '未登録（顔が安定して映ると自動で登録します）',
  secHead: '頭の動き', smoothNote: 'なめらかさを上げると揺れが減り、下げると反応が速くなります。',
  secEyes: '目と眉', easeLow: '閉じにくい', easeHigh: '閉じやすい', linkEyes: '両目のまばたきを揃える（ウインクは残す）',
  autoBlink: '顔が見えないときは自動でまばたき', gaze: '視線を追跡する',
  secQuality: '認識の状態（直近 30 秒）', noData: 'まだ映像がありません。',
  lost: '顔を見失った割合', jitter: '顔の点の揺れ', brightness: '顔の明るさ', noise: '映像のノイズ', recognition: '認識の質', cameraRate: 'カメラ',
  boosted: (g: string) => `${g} 倍に明るく補正中`,
  tipLost: '顔を見失うことが多いようです。顔全体が映っているか、明るさが足りているか確認してください。',
  tipDark: '顔が暗く映っています。顔の正面から照らすと安定します。',
  tipJitter: '顔の点が揺れています。部屋を明るくするか、カメラに少し近づくと安定します。',

  secParts: '追跡する部分', upperBody: '上半身（傾き・前かがみ・ひねり・肩）', arms: '腕（肩・肘・手首）', fingers: '手指（手の向き・指の曲げと開き）',
  partsNote: '腕と手は映っているときだけ動き、画面から外れると待機ポーズへなめらかに戻ります。',
  secBodyGain: '感度となめらかさ', secBodyState: '状態', bodyState: '体（両肩）', detected: '検出中', notDetected: '見つかりません',
  leftArm: '左腕', rightArm: '右腕', leftHand: '左手', rightHand: '右手', sideNote: '左右はアバターから見た向きです。',

  secMouth: '口の動かし方', lipModes: ['カメラ＋マイク', 'カメラのみ', 'マイクのみ'],
  secMic: 'マイク', mic: '使うマイク', formantNote: '低めの声なら左、高めの声なら右に寄せると「あいうえお」の判定が合いやすくなります。',
  secInput: '入力の様子', volume: '音量', vowels: ['あ', 'い', 'う', 'え', 'お'], micOff: 'マイクは止まっています。', micStart: 'マイクを開始',

  secBackground: '背景', backgrounds: ['透過', 'グリーン', 'ブルー', 'マゼンタ', '好きな色'], color: '色',
  backgroundNote: '透過は OBS のブラウザソース用です。ウィンドウキャプチャではグリーンなどの単色にして、OBS でクロマキーをかけます。',
  secView: '映り方', viewNote: '大きさ 1 倍で、顔と上半身がちょうど収まるように自動で合わせます。画面のドラッグで位置、ホイールやピンチで大きさを変えられ、このブラウザに保存されます。', resetView: '表示位置を戻す', secLight: 'ライト',

  secObs: 'OBS で使う', obsNote: '今の設定が入った、アバターだけを透過で表示する URL です。OBS の「ブラウザ」ソースに貼ります。ブラウザソースでカメラを使うには、OBS を --enable-media-stream を付けて起動してください。',
  obsVrm: '自分の VRM は URL では渡せません。その場合は、このページを単色の背景にしてウィンドウキャプチャで取り込んでください。',
  copyUrl: 'OBS 用の URL をコピー',
  secPerf: '動作の重さ', quality: '画質と認識の細かさ', qualities: ['自動', '高', '中', '低'], fpsLimit: '描画の速さ', level: '今の段階',
  levels: ['最高', '高', '中', '軽量', '最軽量'],
  secDisplay: '表示', showStatus: '左上に状態を表示', language: 'Language / 言語',
  secKeys: 'キー操作', keys: 'H: 操作の表示／非表示　C: 正面を登録　1〜6: 表情　0: 表示位置を戻す',
  secReset: '設定', resetNote: '設定はこのブラウザに自動で保存されます。', reset: 'すべて初期値に戻す',
  secAbout: 'このサイトについて', source: 'ソースコード（MIT License）', licenses: '使用しているソフトウェアとモデルのライセンス',

  statRender: '描画', statFace: '顔', statBody: '体', tracking: '追跡中', searching: '顔が見つかりません', cameraStopped: 'カメラ停止中', calibrating: '登録中',
};

export type Dict = typeof ja;

const en: Dict = {
  title: 'VTuber Avatar',
  lead: 'A 3D avatar that follows your movements in real time, using just your camera.',
  privacy: 'Video, audio and VRM files are processed entirely inside this browser. Nothing is ever uploaded.',
  start: 'Start with camera',
  starting: 'Waiting for camera permission…',
  retry: 'Try again',
  later: 'Look around without camera',
  micToo: 'Use the microphone too (voice moves the mouth)',
  loadingModel: 'Loading avatar',
  loadingEngine: 'Preparing tracking',
  engineNote: 'Downloads about 30 MB the first time',
  hideUi: 'Hide controls',
  showUi: 'Show controls',
  hideUiHint: 'Press H or click the page to bring them back',
  settings: 'Settings',
  close: 'Close',
  calibrate: 'Set front',
  cameraOn: 'Start camera',
  cameraOff: 'Stop camera',
  dropHere: 'Drop a VRM here to open it',
  dropNote: 'The file is opened only inside this browser',

  tabAvatar: 'Avatar', tabTracking: 'Face', tabBody: 'Body', tabMouth: 'Mouth', tabLook: 'Look', tabOther: 'Other',

  secModel: 'Model', openVrm: 'Open a VRM file', modelNote: 'Supports VRM 0.x and 1.0. You can also drag and drop a file onto the page.',
  modelPrivacy: 'The file is opened only inside this browser and never uploaded. It is remembered only in this browser’s storage for next time.',
  forgetVrm: 'Delete the saved VRM', samples: 'Included models', license: 'VRM Public License 1.0',
  secEmotion: 'Expression (keys 1–6)', emotions: ['Neutral', 'Happy', 'Angry', 'Sad', 'Relaxed', 'Surprised'],
  secPose: 'Pose',

  secCamera: 'Camera', camera: 'Camera', defaultDevice: 'Automatic', resolution: 'Resolution', mirror: 'Move like a mirror',
  showPreview: 'Show camera picture', showPoints: 'Overlay tracked points',
  secCalibration: 'Calibration', calibrateNote: 'Face the camera with a natural expression and press this (key C). Do it again after moving the camera.',
  clear: 'Clear', calibrated: 'Set', notCalibrated: 'Not set (done automatically once your face is steady)',
  secHead: 'Head', smoothNote: 'More smoothing reduces shaking; less reacts faster.',
  secEyes: 'Eyes and brows', easeLow: 'Harder to close', easeHigh: 'Easier to close', linkEyes: 'Blink both eyes together (winks still work)',
  autoBlink: 'Blink automatically when no face is visible', gaze: 'Track gaze',
  secQuality: 'Tracking quality (last 30 s)', noData: 'No video yet.',
  lost: 'Face lost', jitter: 'Point jitter', brightness: 'Face brightness', noise: 'Image noise', recognition: 'Confidence', cameraRate: 'Camera',
  boosted: (g: string) => `brightened ×${g}`,
  tipLost: 'Your face is often lost. Check that it is fully in view and well lit.',
  tipDark: 'Your face looks dark. Light from the front makes tracking steadier.',
  tipJitter: 'The tracked points are shaking. More light or moving a little closer helps.',

  secParts: 'What to track', upperBody: 'Upper body (lean, twist, shoulders)', arms: 'Arms (shoulders, elbows, wrists)', fingers: 'Hands (palm direction, fingers)',
  partsNote: 'Arms and hands move only while visible and return smoothly to a resting pose.',
  secBodyGain: 'Sensitivity and smoothing', secBodyState: 'Status', bodyState: 'Body (shoulders)', detected: 'Detected', notDetected: 'Not found',
  leftArm: 'Left arm', rightArm: 'Right arm', leftHand: 'Left hand', rightHand: 'Right hand', sideNote: 'Left and right are the avatar’s own.',

  secMouth: 'Mouth source', lipModes: ['Camera + mic', 'Camera', 'Mic'],
  secMic: 'Microphone', mic: 'Microphone', formantNote: 'Move left for a lower voice and right for a higher one to improve vowel detection.',
  secInput: 'Input', volume: 'Volume', vowels: ['a', 'i', 'u', 'e', 'o'], micOff: 'The microphone is off.', micStart: 'Start microphone',

  secBackground: 'Background', backgrounds: ['Transparent', 'Green', 'Blue', 'Magenta', 'Custom'], color: 'Color',
  backgroundNote: 'Transparent is for an OBS browser source. For window capture use a solid color and a chroma key in OBS.',
  secView: 'Framing', viewNote: 'At 1× the face and upper body are fitted automatically. Drag to move, scroll or pinch to zoom; your choice is saved in this browser.', resetView: 'Reset framing', secLight: 'Light',

  secObs: 'Use with OBS', obsNote: 'A URL with your current settings that shows only the avatar on a transparent background. Paste it into an OBS Browser source. To use the camera there, start OBS with --enable-media-stream.',
  obsVrm: 'Your own VRM cannot travel in a URL. For that, use a solid background here and capture this window.',
  copyUrl: 'Copy URL for OBS',
  secPerf: 'Performance', quality: 'Rendering and tracking detail', qualities: ['Auto', 'High', 'Medium', 'Low'], fpsLimit: 'Frame rate', level: 'Current level',
  levels: ['Best', 'High', 'Medium', 'Light', 'Lightest'],
  secDisplay: 'Display', showStatus: 'Show status at top left', language: 'Language / 言語',
  secKeys: 'Keys', keys: 'H: show/hide controls   C: set front   1–6: expression   0: reset framing',
  secReset: 'Settings', resetNote: 'Settings are saved automatically in this browser.', reset: 'Reset everything',
  secAbout: 'About', source: 'Source code (MIT License)', licenses: 'Licenses of the software and models used',

  statRender: 'Render', statFace: 'Face', statBody: 'Body', tracking: 'Tracking', searching: 'No face found', cameraStopped: 'Camera off', calibrating: 'Calibrating',
};

export const DICTS: Record<Language, Dict> = { ja, en };

/** スライダーの名前。 */
export const RANGE_LABELS: Record<RangeKey, readonly [string, string]> = {
  headYawGain: ['左右の回転', 'Turn'], headPitchGain: ['上下の回転', 'Nod'], headRollGain: ['首のかしげ', 'Tilt'],
  headSmoothing: ['頭のなめらかさ', 'Head smoothing'], faceSmoothing: ['表情のなめらかさ', 'Face smoothing'],
  bodyFollow: ['体が頭についてくる量', 'Body follows head'], bodyLean: ['体の傾き（顔の位置）', 'Lean from face position'],
  eyeCloseEase: ['目の閉じやすさ', 'Eye closing'], browGain: ['眉の感度', 'Brow gain'], gazeGain: ['視線の感度', 'Gaze gain'],
  mouthGain: ['カメラの口の感度', 'Camera mouth gain'], micGain: ['マイク音量の補正', 'Mic gain'], noiseGate: ['ノイズを無視する強さ', 'Noise gate'],
  formantScale: ['声の高さ', 'Voice pitch'], vowelStrength: ['口の形の強さ', 'Mouth shape strength'],
  breathing: ['呼吸の大きさ', 'Breathing'], idleMotion: ['自然な揺れ', 'Idle motion'], armAngle: ['腕の下げ具合', 'Arm angle'], elbowBend: ['肘の曲げ具合', 'Elbow bend'],
  upperBodyGain: ['上半身の感度', 'Upper body gain'], armGain: ['腕の動きの大きさ', 'Arm movement size'], fingerGain: ['指の曲げの感度', 'Finger gain'],
  bodySmoothing: ['体と腕のなめらかさ', 'Body smoothing'], handSmoothing: ['手指のなめらかさ', 'Hand smoothing'],
  viewFov: ['画角', 'Field of view'], viewZoom: ['大きさ', 'Zoom'], viewHeight: ['上下の位置', 'Vertical'], viewOffsetX: ['左右の位置', 'Horizontal'],
  avatarYaw: ['体の向き', 'Facing'], lightIntensity: ['明るさ', 'Intensity'], lightYaw: ['光の向き（左右）', 'Direction (side)'],
  lightPitch: ['光の向き（上下）', 'Direction (height)'], ambient: ['環境光', 'Ambient'], rimLight: ['逆光', 'Rim light'],
};

type Pair = readonly [string, string];

export const NOTICES: Record<NoticeKey, Pair> = {
  calibrating: ['登録しています… 正面を向いて、自然な表情でいてください', 'Calibrating… face the camera with a natural expression'],
  calibrated: ['正面を登録しました', 'Front position set'],
  autoCalibrated: ['正面を自動で登録しました（カメラの位置を変えたら登録し直してください）', 'Front position set automatically (set it again after moving the camera)'],
  calibrationFailed: ['登録できませんでした。顔が安定して映っているか確認してください', 'Calibration failed. Make sure your face is steadily visible'],
  noFace: ['顔が見つかりません。カメラに正面を向けてから、もう一度押してください', 'No face found. Face the camera and try again'],
  avatarLoaded: ['読み込みました:', 'Loaded:'],
  settingsReset: ['設定を初期値に戻しました', 'Settings were reset'],
  engineFailed: ['認識を続けられませんでした。カメラを開始し直すか、ページを読み込み直してください', 'Tracking stopped working. Restart the camera or reload the page'],
  bodyFailed: ['体と手の認識を使えませんでした。顔だけで動かします', 'Body and hand tracking is unavailable. Only the face will be tracked'],
  storageFailed: ['このブラウザに保存できませんでした。次回は設定し直しが必要です', 'Could not save in this browser. You will need to set this up again next time'],
  urlCopied: ['URL をコピーしました', 'URL copied'],
  copyFailed: ['コピーできませんでした', 'Could not copy'],
  forgotten: ['保存した VRM を消しました', 'The saved VRM was deleted'],
};

export const VRM_PROBLEMS: Record<VrmProblem, Pair> = {
  notVrm: ['VRM ファイルではありません。拡張子が .vrm の、VRM 0.x か 1.0 のファイルを選んでください', 'This is not a VRM file. Choose a VRM 0.x or 1.0 file'],
  broken: ['ファイルが壊れているか、対応していない形式です', 'The file is damaged or uses an unsupported format'],
  noHumanoid: ['人型の骨が入っていないため、動かせません', 'The model has no humanoid bones and cannot be animated'],
  network: ['モデルを取得できませんでした。通信の状態を確認してください', 'Could not download the model. Check your connection'],
  tooLarge: ['ファイルが大きすぎます（500 MB まで）', 'The file is too large (500 MB maximum)'],
};

const CAMERA_PROBLEMS: Record<MediaProblem, Pair> = {
  denied: ['カメラの使用が許可されていません。アドレスバーのカメラのマークからこのサイトのカメラを「許可」に変え、もう一度試してください。Mac や iPhone では、本体の設定でブラウザのカメラがオフになっていることもあります。',
    'Camera access is blocked. Allow the camera for this site from the icon in the address bar and try again. On Mac or iPhone, also check that the browser may use the camera in the system settings.'],
  missing: ['カメラが見つかりません。カメラをつなぐか、使えるカメラのある端末で開いてください。', 'No camera was found. Connect one, or open this page on a device that has a camera.'],
  busy: ['カメラを開始できません。ほかのアプリ（Zoom や FaceTime など）がカメラを使っていたら終了してください。', 'The camera could not start. Close other apps that may be using it (Zoom, FaceTime, etc.).'],
  insecure: ['このページではカメラを使えません。https:// で始まるアドレスを、通常のブラウザ（Chrome・Edge・Safari・Firefox）で開いてください。',
    'The camera is not available here. Open the https:// address in a regular browser (Chrome, Edge, Safari or Firefox).'],
  lost: ['カメラとの接続が切れました。つなぎ直して、もう一度試してください。', 'The camera was disconnected. Reconnect it and try again.'],
  unknown: ['カメラを開始できませんでした。ページを読み込み直して、もう一度試してください。', 'The camera could not start. Reload the page and try again.'],
};

const MIC_PROBLEMS: Record<MediaProblem, Pair> = {
  denied: ['マイクの使用が許可されていません。口はカメラの映像で動きます。声でも動かすには、アドレスバーのマークからマイクを許可してください。',
    'Microphone access is blocked, so the mouth follows the camera only. Allow the microphone from the address bar to use your voice.'],
  missing: ['マイクが見つかりません。口はカメラの映像で動きます。', 'No microphone was found. The mouth follows the camera only.'],
  busy: ['マイクを開始できません。ほかのアプリがマイクを使っていないか確認してください。', 'The microphone could not start. Check whether another app is using it.'],
  insecure: ['このページではマイクを使えません。https:// で始まるアドレスで開いてください。', 'The microphone is not available here. Open the https:// address.'],
  lost: ['マイクとの接続が切れました。', 'The microphone was disconnected.'],
  unknown: ['マイクを開始できませんでした。', 'The microphone could not start.'],
};

export const pick = (p: Pair, l: Language): string => p[l === 'ja' ? 0 : 1];
export const cameraProblem = (p: MediaProblem, l: Language): string => pick(CAMERA_PROBLEMS[p], l);
export const micProblem = (p: MediaProblem, l: Language): string => pick(MIC_PROBLEMS[p], l);
