# ダウンロード / Downloads

2026-12-03確認。Desktopの公開ベータ版は **v0.2.6-beta.2**、App Store公開版は **0.2.7** です。GitHubの「Code → Download ZIP」はソースコードです。アプリを使う方は下記の実行用ZIPを取得してください。

| 対象 | アプリ | Backend |
|---|---|---|
| Mac（Apple Silicon） | [アプリZIP](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.2/YuiVRMAIStudio_MacOSPublicBeta_v0.2.6-beta.2_macos.zip) | [修正版macos-r1 ZIP](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.1/YuiVRMAIStudio_BackendBundle_v0.2.6-beta.1_macos-r1.zip) |
| Windows（64-bit） | [アプリZIP](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.2/YuiVRMAIStudio_WindowsPublicBeta_v0.2.6-beta.2_windows.zip) | [Backend ZIP](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.1/YuiVRMAIStudio_BackendBundle_v0.2.6-beta.1_windows.zip) |
| iPhone / iPad | [App Store（日本向け無料版）](https://apps.apple.com/jp/app/id6815341780) | 端末内AIだけなら不要 |

起動手順: [Mac](MAC_PUBLIC_BETA.md) / [English Mac setup](MAC_PUBLIC_BETA.en.md) / [Windows](SETUP_GUIDE.md)。Androidの公開アプリはありません。[機能とOSの対応表](RUNTIME_SUPPORT.md)。

Mac BackendはPython実行ファイルの梱包を修正したr1を使用してください。同Releaseの初期Backendを導入済みなら、アプリ再起動後にBackendを更新します。アプリ本体とモデル重みは再梱包で変更していません。[更新手順](BACKEND_UPDATE.md)。

## データとチェックサム / Data and checksums

初回案内から必要データを取得できます。Backendを手動更新する場合は同じRelease・同じOSのZIPを使用します。

- [SHA256SUMS.txt](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.2/SHA256SUMS.txt)
- [アセットmanifest](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.2/YuiVRMAIStudio_AssetManifest.json)
- [AI・音声データ](LOCAL_AI_ASSETS.md) / [Backend追加音声](BACKEND_ASSET_DOWNLOADS.md)

変更のない大容量モデルは旧タグの固定URLとSHAで再利用します。タグだけを新しいものへ置換しないでください。Windows NVIDIAのIrodoriも[Consoleから取得](BACKEND_ASSET_DOWNLOADS.md)でき、手動用は[既存の固定ZIP](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.5-beta.2/YuiVRMAIStudio_IrodoriV41_WindowsNVIDIA_v0.2.5-beta.2.zip)です。

## 更新履歴 / Release notes

[Release notes](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases/download/v0.2.6-beta.2/RELEASE_NOTES.md) / [Release一覧](https://github.com/Tsubame-chan/YuiVRMAIStudio/releases)。`releases/latest`は最新ベータを指すとは限りません。

English: Desktop v0.2.6-beta.2 and iOS 0.2.7 are published. Use the executable app ZIP for your OS, not GitHub's source ZIP. Windows GGUF is not bundled; compatible LiteRT-LM imports are available. macOS uses ad-hoc signing without Developer ID notarization. Publication and successful cross-builds do not establish native Windows acceptance.

Desktop v0.2.6-beta.2: 外部VRMインストーラー用の入口とアバター一覧保存先の固定を追加。[導入仕様](DESKTOP_AVATAR_INSTALL.md)。Backendとモデルは既存の検証済み配布物を再利用します。
