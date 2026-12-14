# PENGIN 演出の既定値

- 日付：2026-12-12
- 状態：承認済み
- 承認：やきまが 2026-12-12 に A 案を承認

## 0. バージョンと制約

- 対象は `Prototype1.0`。設定のスキーマ版と同期方式は現行どおり。
- パッケージのライセンスは MIT。PENGIN の素材は利用者のプロジェクトにあるものを使う。コミットするのはコード・仕様・検証記録で、素材や Git 管理外のアセットへの Unity の参照は含めない。
- 関連する決定は [ADR 0008](../05_Decisions/project/0008-settings-as-source-shared-generation.md) と [ADR 0010](../05_Decisions/project/0010-prototype-integration-branch.md)。

## 1. 動作

- セットアップ画面で設定を新規作成するとき、`Assets/PENGIN/PENGIN_ParticleFX/Prefabs/` の下にある次の Prefab を対応する既存フィールドに割り当てる。見つからない欄と発射音の `fireClip` は空欄にする。

| 設定フィールド | Prefab の相対パス |
|---|---|
| `muzzleFlashPrefab` | `OrdnanceVFX/FX_TankGunMuzzle.prefab` |
| `impactEffectPrefab` | `OrdnanceVFX/FX_TankShellImpact.prefab` |
| `destroyedEffectPrefab` | `Fire/FX_SmolderingWreck.prefab` |
| `destroyedBurstPrefab` | `Explosion/FX_GroundMedium.prefab` |

- 既存設定では、演出欄のボタンを押すと、見つかった Prefab で空欄だけを埋める。現在の割り当てと発射音は保持する。一部の Prefab しか見つからない場合も、見つかった分を割り当てられる。
- 検証と生成は設定に保存した割り当てを使う。演出の空欄は有効で、素材を外して再生成すると、その演出は出力から外れたままになる。再度割り当てるには、演出欄で選ぶかボタンを押す。

## 2. 仕組みへの影響

- 既定値の読み込みはセットアップ画面での新規作成とボタン操作で行う。生成は既存の共有処理を使う。

## 3. テスト

- EditMode 全件。素材あり・素材なし・既存割り当てありを確かめる。解除した素材は、素材が参照可能な状態でも検証と再生成で戻らないことを確かめる。
- PlayMode は `YakimaTankCombatFxPlaybackTests` と `YakimaTankDrivePlayModeTests`。絞り込みが使えなければ報告してから全件を流す。

## 4. 文書

- 仕様一覧と TASKS に検証範囲を記録する。確認結果は要求 ID とともに TASKS と PR 本文に記録する。

## 5. ユーザーに確認してもらうこと

- VRChat 実機で、砲口・着弾・破壊中・破壊の瞬間の演出の向き・大きさ・見え方を確かめる。

## 6. 承認待ちの項目

- なし。
