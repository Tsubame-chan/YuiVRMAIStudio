# 対応環境と機能 / Runtime support

2026-12-02に公開状況を再確認。Desktop **v0.2.6-beta.1**、App Store **0.2.7** が公開されています。[ダウンロード](DOWNLOADS.md)。公開済み、ビルド成功、実機確認済みは異なる状態です。

| 環境 | 標準の端末内AI | 任意モデル | 配布・確認範囲 |
|---|---|---|---|
| Mac | Gemma E2B / 任意E4B | 単一GGUF / 互換LiteRT-LM | Apple Silicon。実モデル取り込み・会話・切替を確認 |
| Windows | Gemma E2B / 任意E4B | 互換LiteRT-LM | 64-bit。GGUFエンジンは未同梱。最新版のWindows実機受入は未完 |
| iPhone / iPad | Gemma E2B / 任意E4B | 0.2.7から単一GGUF / 互換LiteRT-LM | iOS 26以降、日本向け無料版。iPhone16Proの特定モデルで確認。全機種保証ではない |
| Android | ソースに実装がある経路のみ | GGUFは将来対応 | 公開アプリなし。実ビルド・実機受入が必要 |

追加モデルは実験用途です。形式だけで互換性や品質は決まりません。大きいモデルは容量・メモリ・応答時間を増やし、停止やクラッシュの可能性があります。問題があれば標準E2Bへ戻してください。[形式・取り込み・実行環境](LOCAL_MODEL_IMPORT.md)。

## 音声・会話・同期

標準音声は日本語VOICEVOXの5声です。Mac/iOSは日本語Irodoriの3声と英語Kokoroの6声を任意取得できます。Windows/Androidの端末内Irodoriは未対応です。Windows NVIDIA向けIrodoriは[Backend Console](BACKEND_ASSET_DOWNLOADS.md)で取得する別経路です。[音声データ](LOCAL_AI_ASSETS.md)。

端末内会話にBackendは不要です。OpenAI APIにはネット接続・APIキー・API利用料金が必要で、ChatGPTの契約とは別です。会話モデルと音声エンジンは独立して選びます。Realtime等は実験的な機能です。

Backend接続・端末登録により、対応アプリ間でキャラクターの人格・記憶・履歴を共有できます。Direct APIとBackendのキー設定は別です。[Backendの使い方](BACKEND_CONSOLE.md) / [更新手順](BACKEND_UPDATE.md)。Companion v2や外部agentの試験を、既存同期の製品対応と混同しないでください。

VRM 0.x / 1.0を取り込めます。VRChat固有の衣装メニュー・PhysBone・独自シェーダーの完全再現は保証しません。[アバターの準備](AVATAR_IMPORT.md)。Mac版はad-hoc署名で、Developer ID署名・公証は未提供です。

## 未確認の範囲

Windows最新版の初回取得・Backend更新/失敗復元・CPU音声認識・追加モデル切替・VRM取り込みは、実機での受入を継続する項目です。Macの成功やWindows用クロスビルド成功をWindows全体の合格とは扱いません。iPad、Android、全モデル・全音声の個別受入も完了していません。

English: Desktop v0.2.6-beta.1 and iOS 0.2.7 are published. Mac/iOS accept single-file GGUF and compatible LiteRT-LM; Windows accepts compatible LiteRT-LM only, with its GGUF runtime still unbundled. Android has no public app. Native acceptance is narrower than platform build or publication status. Extra models remain experimental. macOS Developer ID signing/notarization is not provided.
