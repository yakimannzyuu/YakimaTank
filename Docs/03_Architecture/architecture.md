# 仕組み

<!-- 仕組みを変えた PR の中で、ここも直す。図と実装が違ったら実装が正。1 図 20 ノードまで。 -->

## 全体構成

設定アセットが正本（ADR 0008）。セットアップウィンドウと AI の連携は同じ検証・生成・配置を使い、生成物から設定を逆算しない。

```mermaid
flowchart LR
  user([利用者]) --> window[セットアップウィンドウ]
  ai([AI]) --> cli[CLI] --> bridge[Editor 連携<br/>ローカル・任意]
  window --> settings[(設定アセット)]
  bridge --> settings
  settings --> validator[検証]
  validator --> service[生成]
  service --> prefab[(生成 Prefab)]
  prefab --> placement[配置]
  placement --> scene[(シーン)]
  placement --> registry[(シーンの車両の一覧)]
  window --> tuning[Play 中の調整]
  bridge --> tuning
  tuning --> vehicle[車両の Udon]
  prefab -.含む.-> vehicle
  vehicle --> physics[Rigidbody・WheelCollider]
```

- 連携は開発用のローカルの追加機能で、パッケージには入らない。連携がなくても、ウィンドウだけで同じことができる。
- 車両の Udon は実行中に設定アセットを読まない（Udon から ScriptableObject は読めない）。値は生成のときに書き、Play 中は Editor から書き直す。

### 実行中の部品

乗車と入力は、生成 Prefab の中の Udon で閉じる。入力の方法と車両の動きは、共通操作値で分ける。運転手が車両（車体と武器）のオーナーになり、オーナーだけが物理を計算して、車体の状態を同期の Udon で、砲塔と発射を武器の同期の Udon で送る（ADR 0009）。HP と復活の世代は、車体のオーナーが生存の状態の Udon で送る。

```mermaid
flowchart LR
  player([プレイヤー]) --> boarding[乗車の判定<br/>Default のトリガー]
  boarding --> seat[座席<br/>VRCStation]
  seat --> desktop[Desktop の入力]
  seat --> vr[VR の入力]
  desktop --> control[(共通操作値)]
  vr --> control
  control --> vehicle[車両の Udon<br/>走行への変換]
  seat --> sync[同期の Udon<br/>所有権・送る・受ける・接触]
  sync -->|接触の速度の変化| vehicle
  vehicle --> physics[Rigidbody・WheelCollider<br/>Walkthrough]
  sync --> net[VRChat の同期<br/>Manual]
  net --> remote[ほかの人の画面<br/>補間して置く]
  registry[(シーンの車両の一覧)] --> sync
  control --> weapon[武器の同期<br/>Weapon・Manual]
  weapon --> shell[砲弾<br/>同期しない]
  shell --> hitbox[命中用のトリガー<br/>ほかの車両]
  hitbox -->|命中の申告<br/>相手のオーナー宛て| life[生存の状態<br/>ルート・Manual]
  life -->|破壊で降ろす| seat
  life -->|復活| vehicle
  life --> net
  weapon --> net
  control --> panel[デバッグ UI<br/>別 Prefab]
  sync --> panel
  sync -->|表示用の速度・運転手| effects[走行の演出<br/>Effects・同期しない]
  life -->|破壊・復活の世代| effects
  effects --> engine[エンジンの音源<br/>車体の中心・3D]
  effects -->|左右の位相| tracks[履帯の表示用 Animator<br/>ルート・左右 2 レイヤー]
```

- 車両は、オーナーの画面で、自分が座っている間だけ物理の更新ごとに共通操作値を読む。座っていない間は `SetDriveInput` を直接使える。オーナー以外の画面では、走行の入力も物理の更新もしない。
- オーナー以外の画面では、車体を kinematic にして物理の形（車体のコライダーと WheelCollider）を無効にし、受けた状態を表示する時刻の前後から補間して置く。
- 車両同士の通常の物理の当たりは外す（オーナー以外の画面では相手の物理の形が無効、同じ人が持つ車両同士はシーンの車両の一覧から `Physics.IgnoreCollision`）。その上で、各オーナーが物理の更新の最初に、自分の車両の速度だけを直す（簡易衝突。ADR 0009）。相手の車両も位置も直接は動かさず、接触のための同期変数やイベントはない。
- 接触に使う相手の姿勢は、自分が持つ車両なら Rigidbody の今の値、ほかの人の車両なら最新の有効な状態を今の時刻まで進めた値（表示の補間とは別）。止まった印のない状態が 1 秒より古ければ、その相手とは計算しない。重なりは、水平面での車体の箱どうしの重なり（静的な関数）。
- 押されている車両は、押す加速がブレーキの減速より大きい間だけ、車輪の張り付きを外し（ブレーキを外して、わずかな駆動のトルク）、ブレーキの減速を速度に掛ける。WheelCollider は、駆動していない車輪を低速でその場に張り付かせるため。
- 座席はルートの下で、砲塔の下の位置の参照に位置だけ付いて行く（座った人は砲塔と一緒に回らない）。座ると車体と武器の両方の所有権を取り、両方そろってから入力を有効にする。
- 武器は、Desktop は頭の向き（車体から見た角度）へ、VR は右手の量で砲塔と砲身を回す。装填して撃つと、発射の番号を進め、砲口の位置と向きをすぐに送る。ほかの人の画面は、最新の角度へ回る速さで寄せ、番号が変わったら見た目の砲弾を出す（欠けとずれは許す）。命中を数えるのは撃った人の画面の砲弾だけで、当たった車両の生存の状態のオーナーへ申告する。
- 生存の状態（ルート、Manual）は、車体のオーナーが HP・復活の世代・撃った車両ごとに処理した命中を、変わったときだけ送る。HP が 0 になると、乗員を降ろし、乗車の判定を無効にし、走行と射撃を止める。待ち時間の後に、オーナーが最初の位置で復活させる。HP のバーは、各クライアントが HP から長さを決め、自分の頭の方へ向ける（同期しない見た目）。
- 車体のコライダーと WheelCollider は `Walkthrough` レイヤーで、プレイヤーと当たらない。元のモデルのトリガーでないコライダーは、生成 Prefab の中で無効にする。
- 走行の演出（ルートの子の `Effects`、同期しない）は、オーナーの画面でもほかの人の画面でも、車体の同期の表示用の速度・角速度だけを読み、生成したモデルの中の表示の輪を回して履帯の位相を進める。物理・操作・同期には書かない。
  - エンジン音は、車体の中心の音源 1 本で、健在・運転手あり（同期した運転手）・クリップありのときだけ鳴らす。運転手がいなくなったら音の高さを保って音量を下げて止め、次に乗ったらアイドルから鳴らす。
  - 生存の状態（HP と復活の世代）を毎フレーム読む。破壊中は輪と位相を止めて音をすぐに止める。新しい世代を読んだら走行表示を 1 回だけ初期化し、そのフレームと、破壊から戻った最初のフレームは距離を加えない。
  - 履帯は、ルートの表示用 Animator（出力 Prefab ごとの Controller。左右 2 レイヤーに状態を 1 つずつ）の、その側の状態に、左右の位相を毎フレーム入れる（`Animator.Play(状態, レイヤー, 位相)`）。止まっていても入れ続け、破壊中は入れない（Animator が最後の姿勢を保つ）。クリップを使えない側は、生成がレイヤーを -1 にして入れない。元のモデルの Animator と Controller には触れない。

## 主要な流れ

### 設定から走行まで

```mermaid
sequenceDiagram
  actor U as 利用者・AI
  participant S as 設定アセット
  participant G as 検証と生成
  participant P as 生成 Prefab
  participant W as シーン
  participant V as 車両の Udon
  U->>S: モデルと対応・値を書く
  U->>G: 生成
  G->>S: 検証（Error なら作らない）
  Note over G,P: 履帯の表示用の Controller は Prefab より先に保存する。以降で失敗したら、Prefab と組で前の中身に戻す
  G->>P: 保存（GUID と中のオブジェクトを保つ）
  G->>P: 読み直して値と参照を確かめる（違えば前の版に戻す）
  U->>W: 配置（配置 ID ごとに 1 台）
  U->>V: Play で走らせる
  U->>V: 作業値を書いて再適用（最初の位置に戻る）
  U->>S: 作業値を設定に保存して生成し直す
```

### 乗車から降車まで

```mermaid
sequenceDiagram
  actor P as プレイヤー
  participant B as 乗車の判定
  participant S as 座席
  participant I as 入力アダプター
  participant C as 共通操作値
  participant V as 車両
  P->>B: Interact
  B->>S: 空いていれば座らせる（UseStation）
  S->>B: 判定を無効にする（誰かが座っている間）
  S->>I: 自分なら Desktop か VR の入力を有効にする
  S->>V: 自分が座っている
  loop 乗っている間
    I->>C: 操作値を書く
    V->>C: 物理の更新ごとに読み、アクセル × ギアで走る
  end
  P->>S: 降りる（Space・ジャンプ）
  S->>I: 入力を止める
  S->>C: 初期値に戻す
  S->>V: 入力を 0 にする（停止中のブレーキで止まる）
  S->>B: 判定を戻す
```

### 乗車から所有権・同期まで

```mermaid
sequenceDiagram
  actor A as 乗る人 A
  participant S as 座席
  participant Y as 同期の Udon（A の画面）
  participant N as VRChat
  participant B as 同期の Udon（B の画面）
  A->>S: 乗車の判定を Interact して座る
  S->>Y: オーナーでなければ所有権を取る（SetOwner）
  N-->>Y: OnOwnershipTransferred（A）
  Y->>Y: 最新の状態から物理を始める・世代を進める
  Y->>S: 入力を有効にする・運転手を A にして送る
  loop 動いている間（送る間隔ごと）
    Y->>N: 状態（位置・姿勢・速度・世代・運転手）
    N-->>B: OnDeserialization（sendTime）
    B->>B: 確かめて履歴に入れ、表示する時刻で補間
  end
  A->>S: 降りる
  S->>Y: 入力を止める・運転手なし
  Y->>N: 止まったら停止の印をつけて最後の状態
  Note over Y,B: 所有権は A のまま。次に乗った人が取る
```

- 3 秒たっても所有権が来ないとき、座ったまま所有権がほかの人へ移ったときは、座席から降ろす。
- 新しいオーナーの状態が所有権の移動の通知より先に届いたら、送った人ごとに保留し、その人へ所有権が移ったときに使う（状態遷移は [diagrams/vehicle-ownership-states.md](diagrams/vehicle-ownership-states.md)）。
- 途中参加では、OnDeserialization が Start より先に来ることがある。車体・武器・生存の状態のどれも、そのとき届いた状態を Start の後に使う（仕様書 0.6.2）。生存の状態はすぐに使う。車体と武器は、届いた状態を通常と同じ確かめ方で覚えておき、Start で自分がオーナーでなければ、Start の中で 1 回だけ使う（車体は履歴を空にした後、武器は角度を描く前）。自分がオーナーなら捨てる。止まった車両は停止の印の状態を 1 回しか送らないので、ここで落とすと、次に誰かが動かすまで最初の位置に見える。

### 車両同士の接触

```mermaid
sequenceDiagram
  participant V as 車両の Udon（オーナー）
  participant Y as 同期の Udon（自車）
  participant R as シーンの車両の一覧
  participant O as 同期の Udon（相手）
  V->>Y: 物理の更新の最初に、速度の変化を求める
  Y->>R: 相手を回す
  Y->>O: 接触用の姿勢（自分が持つなら Rigidbody、ほかの人のなら最新の状態を先読み）
  O-->>Y: 箱の位置と向き・速度（古ければ打ち切り）
  Y->>Y: 水平面の重なり → 寄る分を止める・深さで押し返す
  Y-->>V: 合計して押し返しを上限で切った速度の変化
  V->>V: 速度に足す。押されていれば車輪の張り付きを外す
  V->>V: 走行（角速度と転輪のトルク）
```

- 自分が寄る分だけを自分で消し、相手が寄って来る分は深さに比例した上限つきの加速だけで受ける。遅れて届いた相手の速度を写すと、反動が遅れの分だけ増えるため。
- 押し返しは両方の車両に同じ深さから掛かるので、戦車どうしで押せるのは、押す側の駆動の加速が押される側のブレーキの減速より大きいときだけ（既定値では押せない）。

### 狙って撃つ

```mermaid
sequenceDiagram
  actor A as 乗る人 A
  participant S as 座席
  participant W as 武器の同期（A）
  participant N as VRChat
  participant B as 武器の同期（B の画面）
  A->>S: 座る
  S->>N: SetOwner（ルート）・SetOwner（Weapon）
  N-->>S: 両方の OnOwnershipTransferred
  S->>W: 入力を有効にする（Desktop は目標の角度、VR は速さ）
  loop 狙っている間
    W->>N: 角度（送る間隔ごと）
    N-->>B: 最新の角度へ回る速さで寄せる
  end
  A->>W: 射撃（装填済み）
  W->>W: 番号を進め、砲口を書き、自分の砲弾を出す
  W->>N: すぐに送る
  N-->>B: 番号が変わったら見た目の砲弾
  W->>W: 自分の砲弾がほかの車両の命中用のトリガーに当たる → 相手の生存の状態へ申告（下の図）
```

- 発射の番号は、受けた番号と自分がその武器で前に撃った最後の番号の大きい方から続ける。「撃った人のプレイヤー ID と番号」で命中を見分ける（重複は、申告を受けた側が撃った車両ごとに判定する）。

### 命中から破壊・復活まで

```mermaid
sequenceDiagram
  participant S as 撃った人の画面
  participant O as 相手の車体のオーナー
  participant A as 全員
  S->>S: 自分の砲弾が相手の命中用のトリガーに当たる
  S->>O: 申告（撃った車両の番号・発射の番号・いま見えている相手の復活の世代）
  O->>O: 確かめる → 撃った車両の武器のダメージを引く → 処理した命中を覚える
  O-->>A: 生存の状態（HP・復活の世代・処理した命中）
  A->>A: HP のバー。破壊なら、座っている人は降り、乗車の判定を無効にする
  O->>O: 破壊から待ち時間 → 復活（世代を進め、HP を最大に、車体を最初の位置へ）
  O-->>A: 生存の状態と車体の状態（車体の世代も進む）
```

- 申告は、相手の生存の状態へのオーナー宛ての引数つきのネットワークのイベント（`ReceiveHit`、`[NetworkCallable]`、1 秒に 10 回まで）。送った人は VRChat が付ける（`NetworkCalling.CallingPlayer`）。送り直さない（届く前に相手のオーナーが代わると、その命中は消える）。
- 受けた側は、オーナーか・撃った車両の番号が一覧の範囲の内で自分でないか・送った人が撃った車両の武器のオーナーか・復活の世代が今と同じか・HP が残っているか・発射の番号が負でないか・重複でないかを確かめ、外れたら使わない。重複は、撃った車両ごとに覚えた（撃った人のプレイヤー ID・発射の番号）と比べ、同じ人で番号が以下なら重複。
- ダメージは、届いた値でなく、撃った車両の武器の設定から求める（シーンの車両の一覧から引く）。
- 生存の状態の同期は、車体の同期に混ぜない（送る頻度が違う）。受けた状態は、形式・HP の範囲・世代・配列の長さ・送った時刻を確かめてから使う。状態の遷移は [diagrams/vehicle-life-states.md](diagrams/vehicle-life-states.md)。

### 連携でのコンパイルからテストまで

```mermaid
sequenceDiagram
  participant A as AI
  participant C as CLI
  participant B as 連携
  participant E as Editor
  A->>C: compile
  C->>B: 要求（要求 ID・トークン）
  B->>B: 受け付ける前に記録する
  B->>E: コンパイル
  E-->>B: Reload の後に結果
  A->>C: test-run（PlayMode）
  C->>B: 要求
  B->>E: テストを流す（AI が始めた Play の印）
  Note over B,E: Play に入るときの Reload では、実行中の要求を記録から引き継ぐ
  E-->>B: 結果（件数・失敗・スキップ）
  C->>B: 結果を照会
  B-->>C: 要求 ID・入力のハッシュつきの結果
```

## 共通の部品

| 部品 | 場所 | 用途 |
|---|---|---|
| `YakimaTankVehicle` | Runtime | 走行・制動・旋回・再適用。自分が座っている間は共通操作値から走る（UdonSharp）。オーナーの画面でだけ物理を計算する。物理の更新の最初に接触の速度の変化を足し、押されている間は車輪の張り付きを外す（判定は静的な関数）。破壊の間は入力を止める。復活（`_Respawn`）は、Editor の「最初の位置に戻す」と中の初期化を共用する |
| `YakimaTankVehicleSync` | Runtime | 車体の同期（ルート、Manual）。所有権の切り替え、送る状態の採取と送る間隔、受けた状態の確かめ・保留・履歴・補間・先読み、物理の形の有効・無効、同じ人の車両同士の通常の当たりを外す。車両同士の簡易衝突（接触用の姿勢・水平面の重なり・速度の変化）。演出のための表示用の速度・角速度（オーナーは Rigidbody、ほかの人は最新の受けた状態）。最後に送れた大きさ。計算は静的な関数 |
| `YakimaTankVehicleRegistry` | Runtime | シーンの車両の一覧（同期しない）。始まるときに各車両へ自分と一覧の中の番号を知らせる |
| `YakimaTankResetController` | Runtime | 全車両リセットの受付（#7、Manual。開発ワールドに 1 個置き、シーンの車両の一覧を参照する。配置とボタンは R5）。オーナーだけが全体の要求番号 R を進めて送る。進めるのは、押した人が見ていた基準の R が今の R と同じで、前の R が一覧の全車の 3 領域で適用済みのとき（同じ基準の要求は 1 回に合流し、前の R が未完の間は待たせる）。押した端末は、受理の前に受付のオーナーが代われば同じ基準で送り直す。新しいオーナーは、領域が公開したより新しい番号を引き継ぐ。各端末は受けた R を一覧の各車両の車体の同期・生存の状態・武器の同期へ知らせ、各領域は実際のオーナーのときだけ R ごとに 1 回適用を始める。3 領域は最後に適用した R を状態と同じ送信で送り（同期の形式 2）、受ける側は形式と番号を一組で確かめ、上限（100 万）を超えた番号と受理済みより古い番号の状態を使わない（Start の前の保留と、車体の送った人別の保留も同じ）。R が 0 でも、番号が未知の領域が残る間は完了とせず、次の R を出さない。適用済みにするのは初期化を終えた入口（`_CompleteReset`）だけで、初期化の本体は R3・R4 で結線する。完了は、各端末が 3 領域の番号から数える（完了の通知は送らない）。計算は静的な関数 |
| `YakimaTankWeaponSync` | Runtime | 武器の同期（`Weapon`、Manual）。所有権、砲塔と砲身の角度、装填と発射、送る・受ける（受けた状態の確かめ）、見た目の砲弾、命中の申告。破壊の間は撃たず、復活で自分の領域を戻す。計算は静的な関数 |
| `YakimaTankLife` | Runtime | 生存の状態（ルート、Manual）。命中の申告を受けて確かめ、HP を引き、破壊・復活と HP のバー。HP・復活の世代・処理した命中を送る・受ける（受けた状態の確かめ）。表示の初期化の入口 `_ResetPresentation`（#7 が HP と世代を確定した後に同じクライアントで呼ぶ。Start と状態の通知からも通る）は、有効な基準（オーナーの Start か、受けた有効な状態）の後に、世代ごとに 1 件だけ初期化を求めて保留する。表示先への受け渡しは #15 の S6 で結線する。計算は静的な関数 |
| `YakimaTankVehicleEffects` | Runtime | 走行の演出（同期しない）。車体の同期の表示用の速度・角速度を車両のルートの前と上に写して左右の履帯の速さを求め、転輪と回すだけの輪をその側の距離 ÷ 半径で回し、左右の履帯の位相を距離 ÷ 周期で進める。物理・操作・同期には書かない。止まっている側は角度と位相を保ち、走行表示の初期化（`_ResetDriveDisplay`）で輪を初期の向きに、位相を 0 に戻す。生成がルートの子の `Effects` に 1 つ置き、ルート・車体の同期・生存の状態・表示の輪（生成したモデルの中。WheelCollider とは別）と半径・左右の履帯の中心の間隔の半分（転輪だけから求める）を渡す。輪の初期の向きは渡さず、最初に回す前に自分で読む。Play 中の再適用は 13 項目を書いてから走行表示を初期化する。エンジン音は、左右の速さの大きさの平均から負荷を求めて時定数で平滑化し、音の高さと大きさをアイドルから最大まで補間する（健在・運転手あり・クリップありのときだけ。降りたら音量を時定数で下げて止める）。生存の状態は `_ApplyLife` で読み、破壊中は止め、新しい世代だけ走行表示を 1 回初期化する（毎フレームの監視と #15 の通知が同じ「初期化した世代」を使う）。左右の位相は、生成が渡した表示用 Animator の、その側のレイヤーの状態（完全な名前のハッシュ）に毎フレーム入れる（レイヤーが -1 の側と、0 以上 1 以下でない位相は入れない）。計算は静的な関数 |
| `YakimaTankShell` | Runtime | 砲弾 1 つ（同期しない。使い回す）。弾速と重力で進み、光線で当たりを見る。撃った人のものだけが命中を数える |
| `YakimaTankHitbox` | Runtime | 命中用のトリガー（車体と砲塔）。当たった車両（車体の同期の Udon）と、申告の送り先（生存の状態）を知らせる |
| `YakimaTankControlState` | Runtime | 共通操作値（ハンドル・アクセル・ギアなど）。入力が書き、車両とデバッグ UI が読む |
| `YakimaTankSeat` | Runtime | 座席（VRCStation と同じ GameObject。ルートの下で、砲塔の下の位置の参照に位置だけ付いて行く）。出入りで乗車の判定と入力を切り替え、降りたら初期値に戻す。座ったら車体と武器の所有権を取り、両方来たら入力を有効にする。降りる入力（今はジャンプ）を受けて降ろす（VRCStation の標準の降り方は止める）。破壊されたら降ろし、破壊の間は乗車の判定を無効にする |
| `YakimaTankBoarding` | Runtime | 乗車の判定の Interact |
| `YakimaTankDesktopInput` | Runtime | Desktop の入力（W・S・A・D、視点、左クリック）。変換は静的な関数 |
| `YakimaTankVRInput` | Runtime | VR の入力（左手で走行、右手で砲と射撃）。変換は静的な関数 |
| `YakimaTankDebugPanel` | Runtime | デバッグ UI。共通操作値を箱の大きさで、同期と接触の状態と送った大きさ（車体・武器・生存の状態）を UI の文字で見せる。別 Prefab |
| `YakimaTankSetupSettings` | Editor | 設定アセット（正本）。読み込むときに今の版へ移す |
| `YakimaTankSetupValidator` | Editor | 設定の検証（Error・Warning）。`Walkthrough` レイヤー・砲塔・元のモデルのコライダー・砲塔と砲身を除いた車体のメッシュも見る。履帯の表示用の Controller の置き場所に、この出力 Prefab が使っていないアセットや元のモデルの Controller があれば Error |
| `YakimaTankSettingsWriter` | Editor | 階層パスとアセットの指定で設定を書く（対応・数値・ベクトル・許した bool・演出の素材・履帯の対象・回すだけの輪・砲塔のリストの要素 0 の砲塔と砲身）。項目を省けば今の値を残し、null なら解除する。1 つのファイルに同じ型のアセットが複数あれば、名前か local file ID で 1 つに決める。左右の転輪は、指定があれば `YakimaTankWheelPicker` で階層から拾って書く（形に合わなければ転輪を変えず理由を返す。転輪のパスと一緒には指定できない）。解決できない指定・書けない項目が 1 つでもあれば何も書かない |
| `YakimaTankSetupService` | Editor | 生成（座席・乗車の判定・入力・レイヤー・武器・砲弾・命中用のトリガー・砲口・生存の状態・HP のバー・走行の演出とエンジンの音源・履帯の表示用 Animator と Controller を含む。音源と Animator・Controller は素材がなくても置き、音源のクリップを空に、Animator を無効にする）。ウィンドウと連携が共用する。砲口は砲身の下の印（名前に Muzzle）か砲身のメッシュの前の端。履帯の表示用の Controller は Prefab より先に保存し、失敗したら Prefab と組で前の中身に戻す（この生成で作ったものなら消す） |
| `YakimaTankTrackDisplay` | Editor | 履帯の表示。設定の左右のクリップを、生成車両のルートからのバインド（`Model/…`）で、生成した車両の中の 1 つの SkinnedMeshRenderer のシェイプキーだけに解く（パスの各段の名前が 1 つに決まること。設定の対象があればそれと同じ Renderer。イベント・参照のカーブがないこと。左右で同じ値を動かさないこと）。使える側のクリップを、出力 Prefab ごとの Controller（`<出力 Prefab の名前>_YakimaTankTracks.controller`。左右 2 レイヤー `Left`・`Right` に状態 `Track`）の状態に結線し、使えない側の状態はクリップを持たない。生成し直しても GUID と状態のオブジェクトを保つ |
| `YakimaTankScenePlacement` | Editor | シーンへの配置。車両は生成 Prefab のインスタンスで見分け、その車両を指すデバッグ UI を 1 枚まで許す。ほかの手の変更があれば変えずに止める（UdonSharp が書く上書きは除く）。配置のたびにシーンの車両の一覧を作り直す |
| `YakimaTankSceneRegistry` | Editor | シーンの車両の一覧を作り直す・実際の車両と合っているかを確かめる。車両の中を指す型の古い Network ID（前の版でビルドしたシーン。0.2.0 の同期の Udon・0.6.0 の生存の状態のように、ルートの Udon が増えたとき）を外す。VRChat SDK のビルドの前に、古い ID を外してから確かめ、一覧が合わなければ止める（`YakimaTankRegistryBuildCheck`） |
| `YakimaTankDebugPanelPlacement` | Editor | 入れ物にデバッグ UI を 1 枚置く（開発ワールドの更新が配置の後に呼ぶ） |
| `YakimaTankDebugPanelBuilder` | Editor | パッケージのデバッグ UI の Prefab を作る（作り直すときも使う） |
| `YakimaTankPlayTuning` | Editor | Play 中の再適用・出し直し・作業値の保存。値を受ける Udon（車両・座席・VR の入力・同期・武器・生存の状態・走行の演出）に書く。再適用では、書いた後に走行の演出の表示を初期化する（`_ResetDriveDisplay`）。出し直したら、前の車両を表示していたデバッグ UI を新しい車両につなぎ直す |
| `YakimaTankWorkingValues` | Editor | Play 中の作業値。作った元の設定と組にし、設定が替われば作り直す |
| `YakimaTankRuntimeValues` | Editor | 設定と、値を受ける Udon（車両・座席・VR の入力・同期と接触・武器・生存の状態）で同じ名前の値 |
| `YakimaTankModelPaths` | Editor | モデルの中の階層パス（同じ名前の兄弟は番号つき。名前の中の `\` `/` `[` `]` はエスケープ） |
| `YakimaTankBounds` | Editor | メッシュの範囲（SkinnedMeshRenderer はルートのボーンの座標）。車体・砲塔自身にメッシュがなければ、子から砲塔・砲身の階層を除いて求める |
| `YakimaTankSetupMath` | Editor | 転輪の半径・位置、サスペンションの自動の値 |
| `YakimaTankModelInspector` | Editor | モデルを読むだけで、階層・範囲・軸・名前からの候補を返す（連携の `inspect-model`） |
| `YakimaTankTrackClipRecipe` | Editor | 履帯のクリップを作る入力（#17。Editor 専用）。設定アセットの GUID のフォルダに 1 個置き、設定を一方向に指す（設定・生成車両からは指さない）。左右ごとに、確かめたときのモデル・対象のパス・メッシュの識別、採用したシェイプの名前、前進の順のポーズと、正規の出力として保存したクリップの識別（所有の記録）を持つ。周期は持たない（設定が正本） |
| `YakimaTankTrackClipGenerator` | Editor | 履帯のクリップの候補（元のモデルの SkinnedMeshRenderer とシェイプ）・確かめた入力の記録・再解決と検証。シェイプは名前で探し（メッシュの中の番号は使わない）、生成車両のルートから見たバインドを作る。左右・反対側の割り当て済みのクリップとの書き込み先の重なりを止める（同じ操作で参照を外す側のクリップは照合しない）。誤りは側と原因の診断で返し、1 つでもあればどの側の結果も返さない。解いた結果から、側ごとに 1 周期のクリップ（`Track_L`・`Track_R`。1 秒・ループ）をメモリの中に組み立てる（ポーズ i を i/N 秒、終端を 1 秒に置き、区間ごとに線形。時刻はフレームに丸めない）。保存の前に、書き込み先を突き合わせる（解いた結果のカーブだけでイベントなし・生成車両の形で今の対象のシェイプに結び付く・左右で重ならない）。組み立ての途中で例外が出れば、作ったクリップを捨ててから投げる。保存はしない。画面から独立 |
| `YakimaTankTrackClipSetup` | Editor | セットアップの履帯欄。モデル内パスと前進シェイプ名から一意の候補を選ぶ。通常の「生成」は、選んだ側で素材の割当も正規の出力もない場合に限り、一括適用を先に呼ぶ。明示的な再生成では上書き・参照差し替えを事前に確認する。曲線・アセット保存・車両の結線には既存の生成処理を使う |
| `YakimaTankTrackClipAssets` | Editor | 履帯のクリップの正規の出力の保存。設定アセットの GUID のフォルダの `Track_L.anim`・`Track_R.anim` と `Editor/TrackRecipe.asset`（レシピ）。書く前に所有を確かめ（レシピが正規の場所にあり、正規のパスのクリップがレシピの記録した識別と同じ）、確かめられないか、記録にないアセットが出力先を占めていれば、側とパスを示して何も書かない。保存の直前にもう一度書き込み先を突き合わせる。既存の出力は中身を全部置き換え（GUID と local file ID を保つ）、新しい出力は組み立てたクリップの写しで作る（組み立ての結果は変えないので、失敗しても同じ結果で保存し直せる）。保存したクリップは読み直して組み立てたものと比べる。レシピの入力と所有の記録の保存まで済めば成功。途中で失敗すれば、上書きしたファイルを元のバイトに戻し、今回作ったアセットとフォルダだけを消す。作る側のクリップとレシピのほかに触れず、保存だけでは設定に書き込まない。設定への適用（`Apply`）は、周期（作る側は有限の正の数）と組み立てを先に確かめてから、保存 → `YakimaTankSettingsWriter` で作った側のクリップの参照と周期・明示的に外す側の空の参照を一度に書く → 設定のファイルを読み直して確かめる → レシピの保存、を 1 つの操作にし、どこで失敗しても設定・クリップ・レシピを元に戻す。どちらでもない側には触れない。画面から独立 |
| `YakimaTankWheelPicker` | Editor | 左右の転輪を決まった形の階層から拾う：モデルにただ 1 つある `WheelsRoot` の子の `Left…Suspension`・`Right…Suspension`（`Suspention` も可）の子で、名前が `Wheel` で始まるもの。兄弟の並び順のままで、名前では並べ替えない。形に合わなければ拾わない。Writer が使い、ウィンドウのボタンと連携の `write-settings`（`pickWheels`）から、押したときだけ呼ぶ |
| `TestWorkspace` | Tests/Editor | テストの一時フォルダと、立方体と円柱のモデル |
| `YakimaTankDriveTestBase` | Tests/Runtime | 走行・乗降・同期・接触・武器・生存の判定（PlayMode・ClientSim）。生成物ごとに派生させる。乗降と同期のテストと、ほかの人の車両との接触のテストだけ ClientSim を始める。受ける状態は `_AcceptState` に、受ける命中の申告は `_AcceptHit` に、全車両リセットの受付が受ける要求は `_AcceptRequest` に直接入れ、送る要求にはテストが OnPreSerialization・OnPostSerialization で応える。履帯の試験は、Setup で別に生成した車両（シェイプキーを持つテスト用のモデルに左右のクリップを結線した車両と、右のクリップだけがない車両）で流し、Renderer の重みをフレームの終わりに読む |

## これからの設計

これから足す機能の段階と境界の案は [prototype-plan.md](prototype-plan.md)。この文書は今の実装だけを描く。

#7 の全車両リセット（[SPEC](../02_Specifications/SPEC_2026-12-08_全車両リセット.md)。承認済み）では、開発ワールドのボタンの受付として `YakimaTankResetController` を置き、全体の要求番号を 1 個同期する。車体の同期・生存の状態・武器の同期は、それぞれの状態に、最後に適用した要求番号を 1 個ずつ足して送る。R2 の受付と適用済みの番号までは、上の表の `YakimaTankResetController` の行に入れた（車体の同期・生存の状態・武器の同期の側の扱いも、この行にまとめた）。各領域の初期化の結線（R3・R4）とボタン（R5）は、実装に合わせて表に入れる。全体の図・同期の図と、各同期の行への書き分けは、R6 の最終図で直す。

## そのほかの図

| 図 | ファイル |
|---|---|
| 生成 Prefab のデータ構造 | [diagrams/generated-prefab.md](diagrams/generated-prefab.md) |
| 連携の要求の状態遷移 | [diagrams/request-states.md](diagrams/request-states.md) |
| 車両の所有権の状態遷移 | [diagrams/vehicle-ownership-states.md](diagrams/vehicle-ownership-states.md) |
| 車両の生存の状態の遷移 | [diagrams/vehicle-life-states.md](diagrams/vehicle-life-states.md) |
