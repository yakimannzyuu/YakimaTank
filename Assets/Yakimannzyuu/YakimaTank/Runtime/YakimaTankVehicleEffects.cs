using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 走行の演出（基本演出 SPEC の FX-DRV-01・FX-WHL-01・FX-TRK-01・FX-ENG-01・FX-LIF-01）。車両ごとに 1 つ置き、同期しない。
    /// 車体の同期の表示用の速度・角速度だけを読み、左右の履帯の速さから、転輪と回すだけの輪を回し、左右の履帯の位相を進めて表示用 Animator のその側の状態に入れ、エンジン音の負荷を決める。
    /// 生存の状態を読み、破壊中は輪と位相を止めて音を止め、新しい世代を受けたら走行表示を 1 回だけ初期化する。
    /// オーナーの画面もほかの人の画面も同じ入口から読む。物理・操作・同期には書かない。計算は静的な関数に分けて EditMode で確かめる。
    /// 表示が読む値は表示用速度・表示用角速度・表示用エンジン回転数とその有効性・生存の世代と破壊の有無・運転手の有無だけ（3A-2、形式3で回転数を追加）。
    /// 読んだ値は presentationVelocity ほかに控え、表示・音を止めても走行・同期・復活は進む。
    /// 戦闘の演出（#15）の複製と発射音の音源も、生成がここへ結線する。発砲は武器の同期から <see cref="_PlayFire"/> で（S4）、着弾は砲弾から <see cref="_PlayImpact"/> で受ける（S5）。
    /// 破壊の表示（破壊中の持続表示と撃破の瞬間）は、生存の状態を読む <see cref="_ApplyLife"/> で出す（S6）。生存の状態は確定した変化のたびに表示の初期化の入口からここを呼ぶ。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankVehicleEffects : UdonSharpBehaviour
    {
        /// <summary>速さの大きさがこれより小さい側は止まっているとみなす（m/s）。</summary>
        public const float StopSpeed = 0.01f;

        /// <summary>運転手が降りて下げた音量がこれより小さくなったら、エンジン音を止める。</summary>
        public const float EngineStopVolume = 0.01f;

        /// <summary>エンジン音の高さの上限（SPEC の入力値の範囲）。</summary>
        public const float MaxEnginePitch = 3f;

        /// <summary>
        /// 輪と履帯を 1 フレームで進める時間の上限（秒）。SPEC に値がないので、既定として 0.1 秒（10 FPS 相当）にした。
        /// 通常のフレームは止めず、読み込みや一時停止の後の長いフレームだけを止める。
        /// </summary>
        public const float MaxFrameSeconds = 0.1f;

        private const float FullTurn = 2f * Mathf.PI;

        /// <summary>観戦側の地面照会の周期（秒）。20 Hz から始める（#41 段階1、2026-12-18 決定）。</summary>
        public const float GroundQueryInterval = 0.05f;

        /// <summary>表示輪の上下の差が目標へ追従する時定数（秒）。</summary>
        public const float WheelOffsetResponseSeconds = 0.05f;

        /// <summary>軸の長さがこれより短ければ、向きが決まらないとみなす。</summary>
        private const float MinAxisLength = 1e-6f;

        [Header("輪（Play 中に再適用できる）")]
        [Tooltip("転輪と回すだけの輪を、その側の進んだ距離で回す")]
        public bool animateRoadWheels;

        [Tooltip("左の輪を回すローカルの軸")]
        public Vector3 leftWheelAxis = Vector3.right;

        [Tooltip("右の輪を回すローカルの軸")]
        public Vector3 rightWheelAxis = Vector3.right;

        [Tooltip("左の輪だけ回す向きを逆にする")]
        public bool invertLeftWheels;

        [Tooltip("右の輪だけ回す向きを逆にする")]
        public bool invertRightWheels;

        [Header("履帯（Play 中に再適用できる）")]
        [Tooltip("左の履帯のクリップが 1 周する距離（m）")]
        public float leftTrackCycleMeters = 1f;

        [Tooltip("右の履帯のクリップが 1 周する距離（m）")]
        public float rightTrackCycleMeters = 1f;

        /// <summary>エンジン音の数値（基本演出 SPEC の FX-ENG-01）。設定と同じ名前で受け、Play 中に再適用できる（FX-TUN-01）。</summary>
        [Header("エンジン音（Play 中に再適用できる）")]
        [Tooltip("負荷が最大になる左右の速さの平均（m/s）")]
        public float engineFullLoadSpeed = 4f;

        public float engineIdlePitch = 0.8f;
        public float engineFullPitch = 1.4f;
        public float engineIdleVolume = 0.2f;
        public float engineFullVolume = 0.8f;

        [Tooltip("負荷の変わり方の時定数（秒）。0 ならすぐに変わる")]
        public float engineResponseSeconds = 0.15f;

        /// <summary>車両のルート。速度をこの前（+Z）と上（+Y）の向きに写す。</summary>
        [Header("生成で決まる値")]
        public Transform root;

        public YakimaTankVehicleSync vehicleSync;

        /// <summary>生存の状態。破壊と復活の読み取り元（基本演出 SPEC の FX-LIF-01）。</summary>
        public YakimaTankLife life;

        /// <summary>エンジン音の音源（車体の位置。ループ・自動で鳴らさない・3D）。クリップがなければ鳴らさない。</summary>
        public AudioSource engineSource;

        /// <summary>
        /// 左右の履帯の中心の間隔の半分（m）。生成が転輪の中心から <see cref="HalfTrackWidth"/> で求める。回すだけの輪は入れない。
        /// 表示の Transform の位置からは求めない。転輪の Transform の原点がメッシュの中心とは限らないため。
        /// </summary>
        public float halfTrackWidth;

        /// <summary>表示用の転輪（生成 Prefab の中。WheelCollider とは別）と、その半径（m）。同じ順に並べる。</summary>
        public Transform[] leftRoadWheels = new Transform[0];
        public float[] leftRoadWheelRadii = new float[0];
        public Transform[] rightRoadWheels = new Transform[0];
        public float[] rightRoadWheelRadii = new float[0];

        /// <summary>
        /// 表示転輪と同じ添字の物理輪と、ルート座標の基準中心（生成が渡す。#41 段階1）。
        /// 所有側は物理輪の中心位置を読み、観戦側は基準中心から地面を照会する。回すだけの輪には付けない。
        /// </summary>
        public WheelCollider[] leftPhysicsWheels = new WheelCollider[0];
        public WheelCollider[] rightPhysicsWheels = new WheelCollider[0];
        public Vector3[] leftRoadWheelCenters = new Vector3[0];
        public Vector3[] rightRoadWheelCenters = new Vector3[0];

        /// <summary>サスペンションの長さ（m）と基準の伸びの割合。生成が設定と生成式から渡す。</summary>
        public float suspensionDistance;
        public float suspensionTargetPosition = 0.5f;

        /// <summary>観戦側の地面照会のレイヤー。生成が車両・プレイヤー・ミラーを除いたマスクを渡す。0 なら照会しない。</summary>
        public int groundMask;

        /// <summary>回すだけの輪（起動輪・誘導輪・上部転輪）と、その半径（m）。同じ側の距離・軸・反転で回す。</summary>
        public Transform[] leftExtraWheels = new Transform[0];
        public float[] leftExtraWheelRadii = new float[0];
        public Transform[] rightExtraWheels = new Transform[0];
        public float[] rightExtraWheelRadii = new float[0];

        /// <summary>
        /// 履帯の表示用 Animator（生成車両のルート。基本演出 SPEC「履帯クリップのスクラブ方式」）。左右のレイヤーの状態に、その側の位相を入れる。
        /// </summary>
        public Animator trackAnimator;

        /// <summary>左の履帯の状態があるレイヤーの番号。クリップを使えない側は -1 で、位相を入れない。</summary>
        public int leftTrackLayer = -1;

        /// <summary>左の履帯の状態の、完全な名前（状態機械の名前と状態の名前）のハッシュ。生成が、作った Controller から求める。</summary>
        public int leftTrackState;

        public int rightTrackLayer = -1;
        public int rightTrackState;

        /// <summary>
        /// 発砲の演出の置き場所（ゲーム用の砲口の子の FireEffects。#15 SPEC 1.3・1.5）。閃光か発射音の素材があるときだけ生成し、なければ null。
        /// 受けた発射の姿勢にはこれを合わせ、ゲーム用の砲口は動かさない。
        /// </summary>
        [Header("戦闘の演出（生成で決まる値。#15）")]
        public Transform fireEffects;

        /// <summary>砲口の閃光の複製（FireEffects の子。初期は無効）。素材がなければ null。</summary>
        public GameObject muzzleFlash;

        /// <summary>発射音の音源（FireEffects の子。3D・ループしない・自動で鳴らさない）。発射音の素材がなければ置かず null。</summary>
        public AudioSource fireSource;

        /// <summary>
        /// 着弾の複製の親（生成では Effects の子）。素材がなければ null。Start で車両から外してワールドに固定し、車両の無効化で止め、破棄で消す。
        /// </summary>
        public Transform impactContainer;

        /// <summary>着弾の複製（砲弾と同じ数。初期は無効）。素材がなければ空。</summary>
        public GameObject[] impactSlots = new GameObject[0];

        /// <summary>破壊中の持続表示の複製（Effects の子で車体の中心。初期は無効）。素材がなければ null。</summary>
        public GameObject destroyedEffect;

        /// <summary>破壊の瞬間の複製（Effects の子で車体の中心。初期は無効）。素材がなければ null。</summary>
        public GameObject destroyedBurst;

        /// <summary>最後に読んだ表示用の速度と角速度（ワールドの向き、m/s・rad/s）。表示の入力で、状態へは書き戻さない。</summary>
        [Header("状態（実行中に変わる）")]
        public Vector3 presentationVelocity;
        public Vector3 presentationAngularVelocity;

        /// <summary>最後に読んだ運転手の有無（エンジン音の入力）。</summary>
        public bool presentationDriven;

        /// <summary>最後に読んだ表示用エンジン回転数（rpm）と、その値が使えるか。使えなければ音は速度由来の負荷へ戻す。</summary>
        public float presentationEngineRpm;
        public bool presentationEngineRpmValid;

        /// <summary>この画面が車両の物理を計算しているか。Update が車体の同期から読む。表示輪の取得方法の切り替えにだけ使う。</summary>
        public bool presentationOwnerMode = true;

        /// <summary>表示転輪の上下の差（m、基準中心から上向きが正。左右とも表示転輪と同じ順）。平滑化した後の値。</summary>
        public float[] leftRoadWheelOffsets = new float[0];
        public float[] rightRoadWheelOffsets = new float[0];

        /// <summary>所有側で物理輪の中心を読んだ回数と、観戦側で地面を照会した回数（#41 段階1 の実測用）。</summary>
        public int roadWheelReads;
        public int groundQueries;

        /// <summary>左右の履帯の速さ（m/s、前が正）。止まっているとみなした側は 0。</summary>
        public float leftSpeed;
        public float rightSpeed;

        /// <summary>左右の履帯の位相（0 以上 1 未満）。</summary>
        public float leftTrackPhase;
        public float rightTrackPhase;

        /// <summary>エンジンの負荷（平滑化した後、0〜1）と、音源に入れた音の高さと大きさ。</summary>
        public float engineLoad;
        public float enginePitch;
        public float engineVolume;

        /// <summary>エンジン音を鳴らしている（運転手が降りて音量を下げている間も含む）。</summary>
        public bool engineRunning;

        /// <summary>最後に走行表示を初期化した生存の世代と、最後に読んだ破壊の有無。毎フレームの監視と、外からの通知（#15）で共用する。</summary>
        public int lifeGeneration;
        public bool lifeDestroyed;

        /// <summary>走行表示を初期化した回数（新しい世代と Play 中の再適用）。毎フレームの監視と通知が、同じ世代を 2 回初期化していないかを試験で見る。</summary>
        public int driveResets;

        private bool _prepared;
        private bool _skipDistance = true;
        private bool _wheelsTurned;
        private bool _lifeApplied;
        private bool _engineFading;

        /// <summary>着弾の容器を車両から外した後か。外す前の容器は車両の子のままで、車両と一緒に無効になり消える。</summary>
        private bool _impactsDetached;

        /// <summary>次の着弾に使うスロットの番号。</summary>
        private int _nextImpact;

        private Transform[] _leftWheels;
        private Quaternion[] _leftBases;
        private float[] _leftRadii;
        private float[] _leftAngles;
        private Transform[] _rightWheels;
        private Quaternion[] _rightBases;
        private float[] _rightRadii;
        private float[] _rightAngles;

        private Vector3[] _leftRoadBasePositions;
        private Vector3[] _rightRoadBasePositions;
        private float[] _leftRoadTargets;
        private float[] _rightRoadTargets;
        private bool _lastOwnerMode = true;
        private bool _ownerModeSeen;
        private float _nextGroundQuery;

        private void Start()
        {
            _DetachImpacts();
            _ApplyLife();
        }

        /// <summary>
        /// 着弾の容器を車両から外し、ワールドに固定する（#15 SPEC 1.5）。撃った車両や当たった車両が動いても、粒と音を着弾点に残すため。
        /// 有効・無効の切り替えの最中は Unity が付け替えを拒むので、Start で外す（S2）。
        /// </summary>
        private void _DetachImpacts()
        {
            if (!Utilities.IsValid(impactContainer))
            {
                return;
            }

            impactContainer.SetParent(null, true);
            _impactsDetached = true;
        }

        private void OnEnable()
        {
            // 初回は Start の前で、容器はまだ車両の子。2 回目からは、無効化で止めた容器だけを戻す。
            // スロットは次の着弾まで無効のまま。戻すと、使い終えたスロットが前の地点で鳴り直す。
            if (_impactsDetached && Utilities.IsValid(impactContainer))
            {
                impactContainer.gameObject.SetActive(true);
            }
        }

        /// <summary>
        /// 車両を無効にしたら、着弾のスロットと容器を止め、参照は保つ（SPEC 1.5 の読み替え、2026-12-08）。元の親へは戻さない。
        /// 無効化の最中の付け替えは Unity が拒むため（S2）。外す前なら容器は車両の子なので、車両と一緒に無効になる。
        /// </summary>
        private void OnDisable()
        {
            // 無効化では表示輪を初期位置へ戻し、古い平滑化を捨てる（#41 段階1）。
            _ClearRoadWheelOffsets();
            if (!_impactsDetached)
            {
                return;
            }

            for (int index = 0; index < impactSlots.Length; index++)
            {
                GameObject slot = impactSlots[index];
                if (Utilities.IsValid(slot))
                {
                    slot.SetActive(false);
                }
            }

            if (Utilities.IsValid(impactContainer))
            {
                impactContainer.gameObject.SetActive(false);
            }
        }

        private void OnDestroy()
        {
            // 外した容器は、車両と一緒には消えない。
            if (_impactsDetached && Utilities.IsValid(impactContainer))
            {
                Destroy(impactContainer.gameObject);
            }
        }

        private void Update()
        {
            if (!Utilities.IsValid(vehicleSync))
            {
                return;
            }

            bool driven = Utilities.IsValid(engineSource) && vehicleSync._HasDriver();
            presentationOwnerMode = vehicleSync.isOwnerMode;
            presentationEngineRpmValid = vehicleSync._HasPresentationEngineRpm();
            presentationEngineRpm = presentationEngineRpmValid ? vehicleSync._GetPresentationEngineRpm() : 0f;
            _Step(vehicleSync._GetDisplayVelocity(), vehicleSync._GetDisplayAngularVelocity(), driven, FrameSeconds(Time.deltaTime));
        }

        /// <summary>
        /// 表示輪の上下（#41 段階1）。車体の同期が表示姿勢を書いた後（LateUpdate）に置く。
        /// 所有側は物理輪の中心位置を読み、観戦側は表示姿勢から静的地形だけを 20 Hz で照会する。追加の通信はしない。
        /// 破壊中は固定する。回転は Update の <see cref="_Advance"/> が担い、ここでは位置だけを書く。
        /// </summary>
        private void LateUpdate()
        {
            if (lifeDestroyed)
            {
                return;
            }

            _UpdateRoadWheelPositions(FrameSeconds(Time.deltaTime), Time.time);
        }

        /// <summary>
        /// 1 フレーム分の走行の演出。生存の状態を反映し、破壊中は輪と履帯の位相を止めて音を止める。
        /// driven は運転手がいるか。速度と角速度はワールドの向き（m/s・rad/s）。
        /// </summary>
        public void _Step(Vector3 velocity, Vector3 angularVelocity, bool driven, float deltaTime)
        {
            presentationVelocity = velocity;
            presentationAngularVelocity = angularVelocity;
            presentationDriven = driven;
            _ApplyLife();
            if (lifeDestroyed)
            {
                return;
            }

            _Advance(velocity, angularVelocity, deltaTime);
            _UpdateEngine(driven, deltaTime);
        }

        /// <summary>
        /// 走行表示の初期化。輪を初期の向きに、履帯の位相を 0 に、エンジンの負荷をアイドルに戻し、次のフレームは距離を加えない。
        /// 新しい生存の世代と、Play 中の再適用の後に呼ぶ。鳴っているエンジン音は止めない（頭出ししない）。
        /// 位相 0 はその場で履帯の Animator にも入れる。復活は生存の状態の Update から届き、この Udon の Update がそのフレームで先に済んでいれば、次のフレームまで前の位相が見えるため。
        /// </summary>
        public void _ResetDriveDisplay()
        {
            _Prepare();
            _RestoreWheels();
            _ClearRoadWheelOffsets();
            leftSpeed = 0f;
            rightSpeed = 0f;
            leftTrackPhase = 0f;
            rightTrackPhase = 0f;
            engineLoad = 0f;
            _skipDistance = true;
            _ShowTracks();
            driveResets++;
        }

        /// <summary>
        /// 生存の状態を読む。初めてのときと、受けた世代が前と違うときだけ、走行表示を 1 回初期化する（同じ世代では初期化しない）。
        /// 破壊されていればエンジン音をすぐに止める。破壊から戻った最初のフレームは距離を加えない。
        /// 破壊中の持続表示は HP 0 の間だけ有効にし、撃破の瞬間は、同じ世代で健在を読んだ後に破壊を読んだときだけ出す（#15 SPEC 1.4）。
        /// 毎フレームの監視が呼び、生存の状態の通知（#15）からも呼ぶ。どちらも同じ「初期化した世代」と「読んだ破壊の有無」を見るので、同じ世代を 2 回は初期化せず、同じ撃破を 2 回は出さない。
        /// 生存の状態がまだ有効な基準を持たない（表示の初期化を 1 件も求めていない）間は読まない。Start の前や、非オーナーが受ける前の仮の HP を、見届けた健在にしないため。
        /// </summary>
        public void _ApplyLife()
        {
            bool hasLife = Utilities.IsValid(life);
            if (hasLife && life.presentationRequests == 0)
            {
                return;
            }

            int generation = hasLife ? life.respawnGeneration : 0;
            bool destroyed = hasLife && life._IsDestroyed();
            bool sameGeneration = _lifeApplied && generation == lifeGeneration;

            // 新しい世代は、中間の生死を見ていないので撃破を推定しない（復活の直後に破壊された世代を初めて受けた場合も 0 回）。
            bool burst = sameGeneration && !lifeDestroyed && destroyed;
            if (!sameGeneration)
            {
                _lifeApplied = true;
                lifeGeneration = generation;
                _ResetDriveDisplay();
            }

            if (destroyed)
            {
                _StopEngine();
            }
            else if (lifeDestroyed)
            {
                _skipDistance = true;
            }

            lifeDestroyed = destroyed;
            _ShowDestroyed(destroyed);
            if (burst)
            {
                _PlayBurst();
            }
        }

        /// <summary>
        /// 破壊中の持続表示（#15 SPEC 1.5）。HP 0 の間だけ有効にし、今の状態と同じなら触らない（HP 0 を何度読んでもループを頭出ししない）。
        /// 車体の子なので車体に付いて行く。素材がなければ（null）何もしない。
        /// </summary>
        private void _ShowDestroyed(bool destroyed)
        {
            if (Utilities.IsValid(destroyedEffect) && destroyedEffect.activeSelf != destroyed)
            {
                destroyedEffect.SetActive(destroyed);
            }
        }

        /// <summary>
        /// 撃破の瞬間（#15 SPEC 1.5）。無効にしてから有効にして頭から出す。復活では止めず、素材の寿命まで自然に終わらせる（D2）。次の撃破で使い直す。
        /// 素材がなければ（null）何もしない。
        /// </summary>
        private void _PlayBurst()
        {
            if (Utilities.IsValid(destroyedBurst))
            {
                destroyedBurst.SetActive(false);
                destroyedBurst.SetActive(true);
            }
        }

        /// <summary>
        /// 1 フレーム分のエンジン音。運転手がいる間は、負荷を平滑化して音の高さと大きさを決める（乗った最初のフレームはアイドル）。
        /// 目標の負荷は、使える表示用回転数があれば回転数から、なければ左右の速さから求める（形式3、RF-08 の戻し先）。平滑化はここで1回だけ行う。
        /// 運転手がいなくなったら、音の高さを保ったまま音量を時定数で下げ、<see cref="EngineStopVolume"/> 未満で止める。
        /// 音源・クリップ・数値のどれかが使えなければ止める。
        /// </summary>
        public void _UpdateEngine(bool driven, float deltaTime)
        {
            if (!Utilities.IsValid(engineSource) || !Utilities.IsValid(engineSource.clip) ||
                !EngineValuesUsable(engineFullLoadSpeed, engineIdlePitch, engineFullPitch, engineIdleVolume, engineFullVolume, engineResponseSeconds))
            {
                _StopEngine();
                return;
            }

            bool starting = false;
            if (driven)
            {
                // 降りて音量を下げている途中で乗り直しても、アイドルから頭出しする（SPEC「次に乗ったらアイドルから」）。
                starting = !engineRunning || _engineFading;
                float target = presentationEngineRpmValid
                    ? EngineLoadFromRpm(presentationEngineRpm)
                    : EngineLoadTarget(leftSpeed, rightSpeed, engineFullLoadSpeed);
                engineLoad = starting ? 0f : SmoothLoad(engineLoad, target, deltaTime, engineResponseSeconds);
                enginePitch = Mathf.Lerp(engineIdlePitch, engineFullPitch, engineLoad);
                engineVolume = Mathf.Lerp(engineIdleVolume, engineFullVolume, engineLoad);
                engineRunning = true;
                _engineFading = false;
            }
            else if (engineRunning)
            {
                _engineFading = true;
                engineVolume = FadeVolume(engineVolume, deltaTime, engineResponseSeconds);
                if (engineVolume < EngineStopVolume)
                {
                    _StopEngine();
                    return;
                }
            }
            else
            {
                return;
            }

            // 鳴らす前に高さと大きさを入れる。前の値のまま一瞬鳴らさないため。
            engineSource.pitch = enginePitch;
            engineSource.volume = engineVolume;
            if (starting)
            {
                engineSource.Play();
            }
        }

        /// <summary>エンジン音を止め、負荷を捨てる（次に鳴らすときはアイドルから）。</summary>
        private void _StopEngine()
        {
            if (engineRunning && Utilities.IsValid(engineSource))
            {
                engineSource.Stop();
            }

            engineRunning = false;
            _engineFading = false;
            engineLoad = 0f;
            engineVolume = 0f;
        }

        /// <summary>
        /// 発砲の表示（#15 SPEC 1.3・1.5、FX-FIR-01）。武器の同期が、砲弾を起動した発射ごとに、その発射の位置と向き（ワールド）で 1 回呼ぶ。
        /// 発砲の演出の置き場所（FireEffects）だけをその姿勢に合わせ、閃光は無効にしてから有効にして頭から出し、発射音は 1 本の音源で頭から鳴らす。
        /// 閃光と発射音は独立で、素材のない方（null）は何もしない。ゲーム用の砲口は動かさない。
        /// </summary>
        public void _PlayFire(Vector3 position, Vector3 direction)
        {
            if (Utilities.IsValid(fireEffects))
            {
                // 上の向きは砲口から取る。ワールドの上にすると、車体が横に傾いたときに閃光が砲身の軸まわりに回る。
                Transform muzzle = fireEffects.parent;
                Vector3 up = Utilities.IsValid(muzzle) ? muzzle.up : Vector3.up;
                fireEffects.SetPositionAndRotation(position, Quaternion.LookRotation(direction, up));
            }

            if (Utilities.IsValid(muzzleFlash))
            {
                muzzleFlash.SetActive(false);
                muzzleFlash.SetActive(true);
            }

            if (Utilities.IsValid(fireSource))
            {
                // 鳴っている途中でも頭から鳴らし直す。重ねて鳴らす（PlayOneShot）と、連射で同時に鳴る数に上限がなくなる。
                fireSource.Play();
            }
        }

        /// <summary>
        /// 着弾の表示（#15 SPEC 1.3・1.5、FX-IMP-01）。この車両の砲弾が、既存の判定が採った当たりで止まった後に、その点と法線（ワールド）で 1 回呼ぶ。
        /// 着弾のスロットを順に使い、無効にしてから点へ動かして上（+Y）を法線へ向け、有効にして頭から出す。N 個を使い切ったら先頭から使い直す。
        /// 素材がなければ（スロットが空）何もしない。
        /// </summary>
        public void _PlayImpact(Vector3 point, Vector3 normal)
        {
            int count = impactSlots.Length;
            if (count == 0)
            {
                return;
            }

            int index = _nextImpact % count;
            _nextImpact = (index + 1) % count;
            GameObject slot = impactSlots[index];
            if (!Utilities.IsValid(slot))
            {
                return;
            }

            // 無効にしてから動かす。有効なまま動かすと、鳴っている音が新しい地点へ飛ぶ（S2）。
            slot.SetActive(false);
            slot.transform.SetPositionAndRotation(point, Quaternion.FromToRotation(Vector3.up, ImpactUp(normal)));
            slot.SetActive(true);
        }

        /// <summary>表示用の速度（m/s）と角速度（rad/s。どちらもワールドの向き）で、1 フレーム分進める。</summary>
        public void _Advance(Vector3 velocity, Vector3 angularVelocity, float deltaTime)
        {
            _Prepare();
            if (!Utilities.IsValid(root))
            {
                return;
            }

            float forward = ForwardSpeed(velocity, root.forward);
            float yaw = YawRate(angularVelocity, root.up);
            leftSpeed = StopIfSlow(LeftTrackSpeed(forward, yaw, halfTrackWidth));
            rightSpeed = StopIfSlow(RightTrackSpeed(forward, yaw, halfTrackWidth));
            float elapsed = _skipDistance ? 0f : deltaTime;
            _skipDistance = false;
            float leftDistance = leftSpeed * elapsed;
            float rightDistance = rightSpeed * elapsed;

            // 反転は輪の取り付けの向きにだけ掛け、履帯には掛けない。履帯の正の向きはクリップが決める（SPEC 1.3）。
            leftTrackPhase = AdvancePhase(leftTrackPhase, leftDistance, leftTrackCycleMeters);
            rightTrackPhase = AdvancePhase(rightTrackPhase, rightDistance, rightTrackCycleMeters);
            _ShowTracks();

            if (!animateRoadWheels)
            {
                if (_wheelsTurned)
                {
                    _RestoreWheels();
                    _ClearRoadWheelOffsets();
                }

                return;
            }

            TurnWheels(_leftWheels, _leftBases, _leftRadii, _leftAngles, leftDistance, leftWheelAxis, invertLeftWheels);
            TurnWheels(_rightWheels, _rightBases, _rightRadii, _rightAngles, rightDistance, rightWheelAxis, invertRightWheels);
            _wheelsTurned = true;
        }

        /// <summary>
        /// 輪を並べ、初期の向きを覚える（最初の 1 回だけ）。初期の向きは生成から渡さず、回す前の向きを読む。
        /// 生成 Prefab の向きがそのまま初期の向きなので、配線を増やさずに済むため。
        /// </summary>
        private void _Prepare()
        {
            if (_prepared)
            {
                return;
            }

            _prepared = true;

            // 基準の姿勢を覚える前に外す。輪を書く処理は必ずここを先に通るので、ゲーム用の階層へは 1 度も書かない。
            _DropGameWheels(leftRoadWheels);
            _DropGameWheels(leftExtraWheels);
            _DropGameWheels(rightRoadWheels);
            _DropGameWheels(rightExtraWheels);
            _leftWheels = JoinWheels(leftRoadWheels, leftExtraWheels);
            _leftRadii = JoinRadii(leftRoadWheels, leftRoadWheelRadii, leftExtraWheels, leftExtraWheelRadii);
            _leftBases = CaptureRotations(_leftWheels);
            _leftAngles = new float[_leftWheels.Length];
            _rightWheels = JoinWheels(rightRoadWheels, rightExtraWheels);
            _rightRadii = JoinRadii(rightRoadWheels, rightRoadWheelRadii, rightExtraWheels, rightExtraWheelRadii);
            _rightBases = CaptureRotations(_rightWheels);
            _rightAngles = new float[_rightWheels.Length];
            _leftRoadBasePositions = CapturePositions(leftRoadWheels);
            _rightRoadBasePositions = CapturePositions(rightRoadWheels);
            _leftRoadTargets = new float[CountOf(leftRoadWheels)];
            _rightRoadTargets = new float[CountOf(rightRoadWheels)];
            leftRoadWheelOffsets = new float[CountOf(leftRoadWheels)];
            rightRoadWheelOffsets = new float[CountOf(rightRoadWheels)];
        }

        /// <summary>
        /// 動かすとゲーム用の物まで動く輪を、並びから外す。その輪の表示だけを止め、車両の操作は止めない。
        /// 生成の検証でも止めるが、生成の後に参照を差し替えた車両や、検証がなかった版で生成した車両があるため、ここでも見る。
        /// </summary>
        private void _DropGameWheels(Transform[] wheels)
        {
            for (int index = 0; index < CountOf(wheels); index++)
            {
                Transform wheel = wheels[index];
                if (Utilities.IsValid(wheel) && _MovesGameParts(wheel))
                {
                    Debug.LogError("[YakimaTank] 表示転輪にゲーム用の階層が指定されているので、この輪は動かしません: " + wheel.name, this);
                    wheels[index] = null;
                }
            }
        }

        /// <summary>
        /// 輪の自身か子孫に、車両のルート・砲塔・砲身・砲口・座席・物理のコライダー・命中の判定があるか。
        /// モデルの車体（見た目）だけの階層は見ない。物理と命中の形は別の Transform にあり、動くのは見た目だけのため。生成の検証では止める。
        /// </summary>
        private bool _MovesGameParts(Transform wheel)
        {
            if (Carries(wheel, root) || Utilities.IsValid(wheel.GetComponentInChildren<YakimaTankHitbox>(true)))
            {
                return true;
            }

            if (!Utilities.IsValid(vehicleSync))
            {
                return false;
            }

            YakimaTankWeaponSync weapon = vehicleSync.weapon;
            if (Utilities.IsValid(weapon) && (Carries(wheel, weapon.turret) || Carries(wheel, weapon.barrel) || Carries(wheel, weapon.muzzle)))
            {
                return true;
            }

            YakimaTankSeat seat = vehicleSync.seat;
            if (Utilities.IsValid(seat) && (Carries(wheel, seat.transform) || Carries(wheel, seat.seatAnchor)))
            {
                return true;
            }

            Collider[] colliders = vehicleSync.physicsColliders;
            for (int index = 0; colliders != null && index < colliders.Length; index++)
            {
                if (Utilities.IsValid(colliders[index]) && Carries(wheel, colliders[index].transform))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>wheel を動かすと part も動くか（part が wheel 自身か、その子孫）。</summary>
        private static bool Carries(Transform wheel, Transform part)
        {
            return Utilities.IsValid(part) && part.IsChildOf(wheel);
        }

        /// <summary>
        /// 表示転輪の上下の差を 1 フレーム分進める（#41 段階1）。now は照会周期の判定に使う時刻（秒）。
        /// 所有側は物理輪の中心位置だけを読み、基準中心との差を車体の上向きへ射影してストローク内に収める。
        /// 観戦側は周期ごとに静的地形だけを照会し、判別できない当たり（動的なもの・壁面）では基準へ戻す。
        /// 差は初期位置に毎回足し、現在値には積まない。所有者交代では古い平滑化を捨てる。
        /// </summary>
        public void _UpdateRoadWheelPositions(float deltaTime, float now)
        {
            _Prepare();
            if (!animateRoadWheels || !Utilities.IsValid(root) || !(suspensionDistance > 0f) || !IsFinite(suspensionDistance))
            {
                return;
            }

            if (!_ownerModeSeen || _lastOwnerMode != presentationOwnerMode)
            {
                _ownerModeSeen = true;
                _lastOwnerMode = presentationOwnerMode;
                _ClearRoadWheelOffsets();
                _nextGroundQuery = now;
            }

            if (presentationOwnerMode)
            {
                _ReadOwnerTargets(leftPhysicsWheels, leftRoadWheelCenters, _leftRoadTargets);
                _ReadOwnerTargets(rightPhysicsWheels, rightRoadWheelCenters, _rightRoadTargets);
            }
            else if (now >= _nextGroundQuery)
            {
                _nextGroundQuery = now + GroundQueryInterval;
                _QueryGroundTargets(leftRoadWheels, leftRoadWheelRadii, leftRoadWheelCenters, _leftRoadTargets);
                _QueryGroundTargets(rightRoadWheels, rightRoadWheelRadii, rightRoadWheelCenters, _rightRoadTargets);
            }

            SmoothOffsets(leftRoadWheelOffsets, _leftRoadTargets, deltaTime);
            SmoothOffsets(rightRoadWheelOffsets, _rightRoadTargets, deltaTime);
            ApplyRoadWheelOffsets(root, leftRoadWheels, _leftRoadBasePositions, leftRoadWheelOffsets);
            ApplyRoadWheelOffsets(root, rightRoadWheels, _rightRoadBasePositions, rightRoadWheelOffsets);
        }

        private void _ReadOwnerTargets(WheelCollider[] physicsWheels, Vector3[] centers, float[] targets)
        {
            for (int index = 0; index < targets.Length; index++)
            {
                WheelCollider wheel = physicsWheels != null && index < physicsWheels.Length ? physicsWheels[index] : null;
                if (!Utilities.IsValid(wheel) || !wheel.enabled || centers == null || index >= centers.Length)
                {
                    targets[index] = 0f;
                    continue;
                }

                Vector3 position;
                Quaternion rotation;
                wheel.GetWorldPose(out position, out rotation);
                roadWheelReads++;
                Vector3 local = root.InverseTransformPoint(position);
                targets[index] = OwnerWheelOffset(local.y - centers[index].y, suspensionDistance, suspensionTargetPosition);
            }
        }

        private void _QueryGroundTargets(Transform[] shownWheels, float[] radii, Vector3[] centers, float[] targets)
        {
            for (int index = 0; index < targets.Length; index++)
            {
                if (centers == null || index >= centers.Length || radii == null || index >= radii.Length ||
                    !(radii[index] > 0f) || groundMask == 0)
                {
                    targets[index] = 0f;
                    continue;
                }

                float rest = RestExtension(suspensionDistance, suspensionTargetPosition);
                Vector3 anchor = root.TransformPoint(centers[index] + Vector3.up * rest);
                Vector3 direction = -root.up;
                groundQueries++;
                RaycastHit hit;
                if (!Physics.Raycast(anchor, direction, out hit, suspensionDistance + radii[index], groundMask, QueryTriggerInteraction.Ignore))
                {
                    // 有効な空振りは全伸び。
                    targets[index] = rest - suspensionDistance;
                    continue;
                }

                Collider hitCollider = hit.collider;
                if (!Utilities.IsValid(hitCollider) || Utilities.IsValid(hitCollider.attachedRigidbody) ||
                    !GroundNormalUsable(hit.normal, root.up))
                {
                    // 動的なもの・壁面など判別できない当たりでは基準へ戻す。
                    targets[index] = 0f;
                    continue;
                }

                targets[index] = SpectatorWheelOffset(hit.distance, radii[index], suspensionDistance, suspensionTargetPosition);
            }
        }

        /// <summary>表示輪を初期位置へ戻し、上下の差と目標を捨てる。</summary>
        private void _ClearRoadWheelOffsets()
        {
            if (!_prepared)
            {
                return;
            }

            ClearOffsets(leftRoadWheelOffsets, _leftRoadTargets);
            ClearOffsets(rightRoadWheelOffsets, _rightRoadTargets);
            ApplyRoadWheelOffsets(root, leftRoadWheels, _leftRoadBasePositions, leftRoadWheelOffsets);
            ApplyRoadWheelOffsets(root, rightRoadWheels, _rightRoadBasePositions, rightRoadWheelOffsets);
        }

        private static void ClearOffsets(float[] offsets, float[] targets)
        {
            if (offsets != null)
            {
                for (int index = 0; index < offsets.Length; index++)
                {
                    offsets[index] = 0f;
                }
            }

            if (targets != null)
            {
                for (int index = 0; index < targets.Length; index++)
                {
                    targets[index] = 0f;
                }
            }
        }

        private static void SmoothOffsets(float[] offsets, float[] targets, float deltaTime)
        {
            if (offsets == null || targets == null)
            {
                return;
            }

            for (int index = 0; index < offsets.Length && index < targets.Length; index++)
            {
                offsets[index] = SmoothOffset(offsets[index], targets[index], deltaTime, WheelOffsetResponseSeconds);
            }
        }

        private void _RestoreWheels()
        {
            RestoreWheels(_leftWheels, _leftBases, _leftAngles);
            RestoreWheels(_rightWheels, _rightBases, _rightAngles);
            _wheelsTurned = false;
        }

        /// <summary>
        /// 左右の履帯の位相を、表示用 Animator のその側のレイヤーの状態に入れる。止まっていても毎フレーム入れる（T1 で、入れ続けても位相を保つと確かめた）。
        /// 位相が変わったときだけ入れる案は採らない。Animator が無効から戻ると既定の状態に戻り、止まっている間は表示が位相とずれたままになるため。
        /// </summary>
        private void _ShowTracks()
        {
            if (!Utilities.IsValid(trackAnimator))
            {
                return;
            }

            if (ShouldShowTrack(leftTrackLayer, leftTrackPhase))
            {
                trackAnimator.Play(leftTrackState, leftTrackLayer, leftTrackPhase);
            }

            if (ShouldShowTrack(rightTrackLayer, rightTrackPhase))
            {
                trackAnimator.Play(rightTrackState, rightTrackLayer, rightTrackPhase);
            }
        }

        // ---- 計算（EditMode で確かめる） ----

        /// <summary>前進の速さ v（m/s）。速度を車両のルートの前の向きに写す。</summary>
        public static float ForwardSpeed(Vector3 velocity, Vector3 forward)
        {
            return Vector3.Dot(velocity, forward);
        }

        /// <summary>旋回の速さ ω（rad/s、右旋回が正）。角速度を車両のルートの上の向きに写す。</summary>
        public static float YawRate(Vector3 angularVelocity, Vector3 up)
        {
            return Vector3.Dot(angularVelocity, up);
        }

        /// <summary>左の履帯の速さ uL = v + ωb。</summary>
        public static float LeftTrackSpeed(float forwardSpeed, float yawRate, float halfWidth)
        {
            return forwardSpeed + yawRate * halfWidth;
        }

        /// <summary>右の履帯の速さ uR = v − ωb。</summary>
        public static float RightTrackSpeed(float forwardSpeed, float yawRate, float halfWidth)
        {
            return forwardSpeed - yawRate * halfWidth;
        }

        /// <summary>大きさが <see cref="StopSpeed"/> より小さい速さと、有限でない速さは 0 にする。</summary>
        public static float StopIfSlow(float speed)
        {
            float size = Mathf.Abs(speed);
            return size >= StopSpeed && size <= float.MaxValue ? speed : 0f;
        }

        /// <summary>1 フレームで進める秒数。<see cref="MaxFrameSeconds"/> より長いフレームは上限で止める。</summary>
        public static float FrameSeconds(float deltaTime)
        {
            // 長いフレームをそのまま掛けると、そのフレームの瞬間の速さで長い距離を一度に進め、輪と履帯が飛ぶ。
            // 止めた分は後のフレームで取り戻さない。表示の速さは瞬間の値で、止めた間に実際に進んだ距離ではないため。
            return Mathf.Min(deltaTime, MaxFrameSeconds);
        }

        /// <summary>
        /// エンジンの目標の負荷。左右の速さの大きさの平均を全負荷の速さで割り、0〜1 に収める。全負荷の速さが正の有限でなければ 0。
        /// </summary>
        public static float EngineLoadTarget(float leftSpeed, float rightSpeed, float fullLoadSpeed)
        {
            // 速い側だけ（max）にすると、片側だけ動く旋回が強く聞こえる。左右の和（|uL+uR|/2）にすると、超信地旋回がアイドルになる（SPEC）。
            if (!(fullLoadSpeed > 0f) || !IsFinite(fullLoadSpeed))
            {
                return 0f;
            }

            return Mathf.Clamp01((Mathf.Abs(leftSpeed) + Mathf.Abs(rightSpeed)) * 0.5f / fullLoadSpeed);
        }

        /// <summary>
        /// 表示用エンジン回転数から目標の負荷へ戻す（形式3）。800 rpm が 0、3200 rpm が 1。
        /// 範囲の外と有限でない値は 0〜1 に収める。平滑化は呼び出し側で1回だけ行う。
        /// </summary>
        public static float EngineLoadFromRpm(float engineRpm)
        {
            if (!(engineRpm >= YakimaTankVehicleSync.IdleEngineRpm))
            {
                return 0f;
            }

            return Mathf.Clamp01((engineRpm - YakimaTankVehicleSync.IdleEngineRpm)
                                 / (YakimaTankVehicleSync.MaxEngineRpm - YakimaTankVehicleSync.IdleEngineRpm));
        }

        /// <summary>負荷を、時定数 responseSeconds（秒）で目標へ近づける。係数は 1 − exp(−Δt/τ)。τ が 0 ならすぐに目標にする。</summary>
        public static float SmoothLoad(float load, float target, float deltaTime, float responseSeconds)
        {
            if (!(responseSeconds > 0f))
            {
                return target;
            }

            return load + (target - load) * (1f - Mathf.Exp(-deltaTime / responseSeconds));
        }

        /// <summary>運転手が降りた後の音量。時定数 responseSeconds（秒）で 0 へ下げる。τ が 0 ならすぐに 0。</summary>
        public static float FadeVolume(float volume, float deltaTime, float responseSeconds)
        {
            if (!(responseSeconds > 0f))
            {
                return 0f;
            }

            return volume * Mathf.Exp(-deltaTime / responseSeconds);
        }

        /// <summary>
        /// エンジン音の数値が使えるか（SPEC の入力値の範囲）。全負荷の速さは正の有限、高さは 0 &lt; アイドル ≦ 最大 ≦ 3、
        /// 大きさは 0 ≦ アイドル ≦ 最大 ≦ 1、時定数は 0 以上の有限。
        /// </summary>
        public static bool EngineValuesUsable(float fullLoadSpeed, float idlePitch, float fullPitch, float idleVolume, float fullVolume, float responseSeconds)
        {
            return fullLoadSpeed > 0f && IsFinite(fullLoadSpeed)
                   && idlePitch > 0f && idlePitch <= fullPitch && fullPitch <= MaxEnginePitch
                   && idleVolume >= 0f && idleVolume <= fullVolume && fullVolume <= 1f
                   && responseSeconds >= 0f && IsFinite(responseSeconds);
        }

        /// <summary>
        /// 左右の履帯の中心の間隔の半分 b。転輪の中心の x（車両のルートの座標）を側ごとに平均し、左右の差の半分にする。
        /// 片側に転輪がなければ 0。
        /// </summary>
        public static float HalfTrackWidth(float[] leftX, float[] rightX)
        {
            if (leftX == null || rightX == null || leftX.Length == 0 || rightX.Length == 0)
            {
                return 0f;
            }

            return Mathf.Abs(Average(rightX) - Average(leftX)) * 0.5f;
        }

        /// <summary>輪の角度（rad）に、進んだ距離 ÷ 半径を足し、0 以上 2π 未満に折り返す。半径か距離が使えなければ角度を変えない。</summary>
        public static float AdvanceAngle(float angle, float distance, float radius)
        {
            if (!(radius > 0f) || !IsFinite(radius) || !IsFinite(distance))
            {
                return angle;
            }

            float next = angle + distance / radius;
            float wrapped = next - Mathf.Floor(next / FullTurn) * FullTurn;
            return wrapped >= 0f && wrapped < FullTurn ? wrapped : 0f;
        }

        /// <summary>履帯の位相 φ' = frac(φ + 距離 ÷ 周期)。周期か距離が使えなければ位相を変えない。</summary>
        public static float AdvancePhase(float phase, float distance, float cycle)
        {
            if (!(cycle > 0f) || !IsFinite(cycle) || !IsFinite(distance))
            {
                return phase;
            }

            float next = phase + distance / cycle;
            float fraction = next - Mathf.Floor(next);

            // 0 のわずかに手前は、丸めで 1 になる。位相 0 と 1 は同じ姿勢なので 0 にする。
            return fraction >= 0f && fraction < 1f ? fraction : 0f;
        }

        /// <summary>着弾の上の向き。法線の向き（長さ 1）で、法線が使えない（長さが 0 に近い・有限でない）ときはワールドの上（#15 SPEC 1.3）。</summary>
        public static Vector3 ImpactUp(Vector3 normal)
        {
            float length = normal.magnitude;
            if (!(length > MinAxisLength) || !IsFinite(length))
            {
                return Vector3.up;
            }

            return normal / length;
        }

        /// <summary>その側の履帯に位相を入れるか。クリップを使えない側（レイヤーが負）と、0 以上 1 以下でない位相（NaN を含む）では入れない。</summary>
        public static bool ShouldShowTrack(int layer, float phase)
        {
            return layer >= 0 && phase >= 0f && phase <= 1f;
        }

        /// <summary>初期の向きに、ローカルの軸まわりの回転を掛ける。反転なら逆に回す。軸が使えなければ初期の向きのまま。</summary>
        public static Quaternion WheelRotation(Quaternion baseRotation, Vector3 axis, float angle, bool invert)
        {
            float length = axis.magnitude;
            if (!(length > MinAxisLength) || !IsFinite(length))
            {
                return baseRotation;
            }

            float degrees = (invert ? -angle : angle) * Mathf.Rad2Deg;
            return baseRotation * Quaternion.AngleAxis(degrees, axis / length);
        }

        /// <summary>その側の輪を、進んだ距離だけ回す。参照のない輪と、半径の使えない輪は飛ばす。</summary>
        public static void TurnWheels(Transform[] wheels, Quaternion[] bases, float[] radii, float[] angles, float distance, Vector3 axis, bool invert)
        {
            if (distance == 0f)
            {
                return;
            }

            for (int index = 0; index < wheels.Length; index++)
            {
                Transform wheel = wheels[index];
                if (!Utilities.IsValid(wheel))
                {
                    continue;
                }

                angles[index] = AdvanceAngle(angles[index], distance, radii[index]);
                wheel.localRotation = WheelRotation(bases[index], axis, angles[index], invert);
            }
        }

        /// <summary>輪を初期の向きに戻し、角度を 0 にする。</summary>
        public static void RestoreWheels(Transform[] wheels, Quaternion[] bases, float[] angles)
        {
            for (int index = 0; index < wheels.Length; index++)
            {
                angles[index] = 0f;
                Transform wheel = wheels[index];
                if (Utilities.IsValid(wheel))
                {
                    wheel.localRotation = bases[index];
                }
            }
        }

        /// <summary>基準の伸び x0 = L × (1 − targetPosition)。L が使えなければ 0。</summary>
        public static float RestExtension(float suspensionDistance, float targetPosition)
        {
            if (!(suspensionDistance > 0f) || !IsFinite(suspensionDistance) || !IsFinite(targetPosition))
            {
                return 0f;
            }

            return suspensionDistance * (1f - Mathf.Clamp01(targetPosition));
        }

        /// <summary>
        /// 所有側の上下の差。実測した中心の基準中心からの上向きの差を、ストロークの範囲
        /// [x0 − L, x0] に収める。有限でなければ基準（0）へ戻す。
        /// </summary>
        public static float OwnerWheelOffset(float measuredDelta, float suspensionDistance, float targetPosition)
        {
            float rest = RestExtension(suspensionDistance, targetPosition);
            if (rest == 0f && !(suspensionDistance > 0f) || !IsFinite(measuredDelta))
            {
                return 0f;
            }

            return Mathf.Clamp(measuredDelta, rest - suspensionDistance, rest);
        }

        /// <summary>
        /// 観戦側の上下の差。照会の距離 d から伸び x = clamp(d − r, 0, L) を求め、差は x0 − x。
        /// 距離・半径が使えなければ基準（0）へ戻す。
        /// </summary>
        public static float SpectatorWheelOffset(float distance, float radius, float suspensionDistance, float targetPosition)
        {
            if (!(radius > 0f) || !IsFinite(radius) || !IsFinite(distance) || !(suspensionDistance > 0f))
            {
                return 0f;
            }

            float extension = Mathf.Clamp(distance - radius, 0f, suspensionDistance);
            return RestExtension(suspensionDistance, targetPosition) - extension;
        }

        /// <summary>上下の差を時定数で目標へ近づける。係数は 1 − exp(−Δt/τ)。</summary>
        public static float SmoothOffset(float current, float target, float deltaTime, float responseSeconds)
        {
            if (!IsFinite(current) || !IsFinite(target))
            {
                return 0f;
            }

            if (!(responseSeconds > 0f) || !(deltaTime > 0f))
            {
                return deltaTime > 0f ? target : current;
            }

            return current + (target - current) * (1f - Mathf.Exp(-deltaTime / responseSeconds));
        }

        /// <summary>地面の法線として使えるか。車体の上向きとの内積が 0.5 以上（斜面は約 60° まで）で、壁面を除く。</summary>
        public static bool GroundNormalUsable(Vector3 normal, Vector3 up)
        {
            float normalLength = normal.magnitude;
            float upLength = up.magnitude;
            if (!(normalLength > MinAxisLength) || !(upLength > MinAxisLength) ||
                !IsFinite(normalLength) || !IsFinite(upLength))
            {
                return false;
            }

            return Vector3.Dot(normal / normalLength, up / upLength) >= 0.5f;
        }

        /// <summary>
        /// 表示転輪の位置を、初期位置に車体の上向きの差を足した所へ置く。
        /// 変位は親の座標へ変換するので、回転・縮尺のある親でも取付位置を保つ。現在値には積まない。
        /// </summary>
        public static void ApplyRoadWheelOffsets(Transform root, Transform[] wheels, Vector3[] basePositions, float[] offsets)
        {
            if (!Utilities.IsValid(root) || wheels == null || basePositions == null || offsets == null)
            {
                return;
            }

            for (int index = 0; index < wheels.Length && index < basePositions.Length && index < offsets.Length; index++)
            {
                Transform wheel = wheels[index];
                if (!Utilities.IsValid(wheel))
                {
                    continue;
                }

                Vector3 displacement = root.TransformVector(Vector3.up * offsets[index]);
                Transform parent = wheel.parent;
                Vector3 local = Utilities.IsValid(parent) ? parent.InverseTransformVector(displacement) : displacement;
                wheel.localPosition = basePositions[index] + local;
            }
        }

        public static bool IsFinite(float value)
        {
            return Mathf.Abs(value) <= float.MaxValue;
        }

        private static float Average(float[] values)
        {
            float sum = 0f;
            for (int index = 0; index < values.Length; index++)
            {
                sum += values[index];
            }

            return sum / values.Length;
        }

        private static int CountOf(Transform[] wheels)
        {
            return wheels == null ? 0 : wheels.Length;
        }

        private static Transform[] JoinWheels(Transform[] road, Transform[] extra)
        {
            int roadCount = CountOf(road);
            int extraCount = CountOf(extra);
            Transform[] joined = new Transform[roadCount + extraCount];
            for (int index = 0; index < roadCount; index++)
            {
                joined[index] = road[index];
            }

            for (int index = 0; index < extraCount; index++)
            {
                joined[roadCount + index] = extra[index];
            }

            return joined;
        }

        /// <summary>輪と同じ順に半径を並べる。半径の配列が輪より短ければ、足りない輪の半径は 0（回さない）。</summary>
        private static float[] JoinRadii(Transform[] road, float[] roadRadii, Transform[] extra, float[] extraRadii)
        {
            int roadCount = CountOf(road);
            int extraCount = CountOf(extra);
            float[] joined = new float[roadCount + extraCount];
            for (int index = 0; index < roadCount; index++)
            {
                joined[index] = roadRadii != null && index < roadRadii.Length ? roadRadii[index] : 0f;
            }

            for (int index = 0; index < extraCount; index++)
            {
                joined[roadCount + index] = extraRadii != null && index < extraRadii.Length ? extraRadii[index] : 0f;
            }

            return joined;
        }

        private static Vector3[] CapturePositions(Transform[] wheels)
        {
            Vector3[] positions = new Vector3[CountOf(wheels)];
            for (int index = 0; index < positions.Length; index++)
            {
                Transform wheel = wheels[index];
                positions[index] = Utilities.IsValid(wheel) ? wheel.localPosition : Vector3.zero;
            }

            return positions;
        }

        private static Quaternion[] CaptureRotations(Transform[] wheels)
        {
            Quaternion[] rotations = new Quaternion[wheels.Length];
            for (int index = 0; index < wheels.Length; index++)
            {
                Transform wheel = wheels[index];
                rotations[index] = Utilities.IsValid(wheel) ? wheel.localRotation : Quaternion.identity;
            }

            return rotations;
        }
    }
}
