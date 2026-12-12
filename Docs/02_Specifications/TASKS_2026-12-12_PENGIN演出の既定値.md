# 作業の分解：PENGIN 演出の既定値

- 仕様書：[PENGIN 演出の既定値](SPEC_2026-12-12_PENGIN演出の既定値.md)
- ブランチ：`codex/pengin-effect-defaults`（PR の向け先は `Prototype1.0`）

## 作業

- [x] 素材あり・素材なし・既存割り当てありと、解除後の再生成を確かめるテストを書く。
- [x] 新規作成時の割り当てと、既存設定の演出欄で空欄を埋める操作を実装する。
- [ ] C#・UdonSharp、EditMode 全件と指定の PlayMode 2 クラスを検証し、要求 ID と結果を記録する。
- [ ] 差分・公開範囲・検証の証拠のレビューを通す。
- [ ] `Prototype1.0` 向けの PR に、VRChat 実機で確かめる項目を書く。

## 検証記録

| 検証 | 要求 ID | 結果 |
|---|---|---|
| Unity Editor 連携の接続 | | 対象 checkout の Editor に接続できず。要求は受付前 |
| C#・UdonSharp（Editor 連携） | | 未実施 |
| EditMode 全件（素材あり・素材なし・既存割り当てありを含む） | | 未実施 |
| PlayMode 指定 2 クラス | | 未実施 |

- 補足として Unity 2022.3.22f1 同梱の C# コンパイラで、Editor 本体と Editor テストのアセンブリをコンパイルした。Editor の再読み込みとテストの実行は未確認。
- VRChat 実機で、砲口・着弾・破壊中・破壊の瞬間の演出の向き・大きさ・見え方を確かめる。

## 再開の状態

- 最後に終えた段階：セットアップ画面の変更と EditMode テストの追加。
- 対象 checkout を開いた Editor に接続できたら、C#・UdonSharp のコンパイルと、指定の EditMode・PlayMode を実行する。
