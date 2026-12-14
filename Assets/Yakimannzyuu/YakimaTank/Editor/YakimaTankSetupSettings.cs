using System;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// セットアップの正本（ADR 0008）。モデルの対応は元のモデルのアセットの中のオブジェクトを指し、
    /// シーンのインスタンスは指さない。生成物から逆算しない。
    /// </summary>
    [CreateAssetMenu(fileName = "YakimaTankSetup", menuName = "YakimaTank/Setup Settings")]
    public sealed class YakimaTankSetupSettings : ScriptableObject, ISerializationCallbackReceiver
    {
        public const int CurrentSchemaVersion = 7;

        public int schemaVersion = CurrentSchemaVersion;

        [Header("モデル")]
        public GameObject modelPrefab;

        [Tooltip("モデルの前が +Z、上が +Y になるように、モデルのルートの回転の上から掛ける回転（度）")]
        public Vector3 modelRotation;

        [Header("対応（元のモデルの中の Transform）")]
        public Transform body;
        public Transform[] leftWheels = new Transform[0];
        public Transform[] rightWheels = new Transform[0];

        [Tooltip("砲塔のリスト。今の版で生成できるのは 1 組だけ（要素 0）。2 組以上あっても、余分な組を自動では消さない")]
        public YakimaTankTurretEntry[] turrets = new YakimaTankTurretEntry[0];

        /// <summary>版 6 までの砲塔。古いアセットを読むためだけに残す。読み込みで <see cref="turrets"/> の要素 0 へ移す。</summary>
        [SerializeField, HideInInspector] internal Transform turret;

        /// <summary>版 6 までの砲身。<see cref="turret"/> と一緒に移す。</summary>
        [SerializeField, HideInInspector] internal Transform barrel;

        [Header("車両構成（今の版では既定値だけを生成できる）")]
        [Tooltip("今の版で生成できるのは WheelCollider だけ")]
        public YakimaTankDriveType driveType = YakimaTankDriveType.WheelCollider;

        [Tooltip("座席の乗員ロール。座席が 1 つなので、今の版では操縦と砲手の両方が要る")]
        public YakimaTankCrewRoles seatRoles = YakimaTankCrewRoles.Driver | YakimaTankCrewRoles.Gunner | YakimaTankCrewRoles.Commander | YakimaTankCrewRoles.Loader;

        [Tooltip("装甲。今はダメージに使わない（ダメージは一律）")]
        public YakimaTankArmorZone[] armorZones = new YakimaTankArmorZone[0];

        [Header("走行（Play 中に再適用できる）")]
        public float mass = 20000f;
        public float driveTorque = 12000f;
        public float brakeTorque = 60000f;
        public float idleBrakeTorque = 20000f;
        public float maxForwardSpeed = 10f;
        public float maxReverseSpeed = 4f;
        public float maxTurnRate = 30f;
        public float turnAcceleration = 90f;
        public Vector3 centerOfMassOffset;

        [Header("座席（Play 中に再適用できる）")]
        [Tooltip("砲塔の範囲の上面の中央（自動の位置）から、砲塔から見た向きでずらす量（m）。砲塔が回ると、ずらした位置も一緒に回る")]
        public Vector3 seatOffset;

        [Header("操作（VR。Play 中に再適用できる）")]
        [Tooltip("グリップ・トリガーを握った（引いた）とみなす値（0〜1）")]
        public float gripThreshold = 0.5f;

        [Tooltip("ねじりの最大角（度）。手の先をこれだけ左右・上下に向けると入力が端になる")]
        public float maxTwistAngle = 45f;

        [Tooltip("前後の最大距離（m。左手だけ）。これだけ動かすと入力が端になる")]
        public float maxPushDistance = 0.15f;

        [Tooltip("前進後退入力（-1〜1）がこれより後ろにある間は後退のギア")]
        public float reverseThreshold = 0.5f;

        [Tooltip("向き・前後・トリガーを -1〜1・0〜1 にした後に掛ける不感帯")]
        public float deadzone = 0.1f;

        [Header("同期（Play 中に再適用できる）")]
        [Tooltip("動いている間に送る間隔（秒、0.05〜1）")]
        public float sendInterval = 0.1f;

        [Tooltip("新しい状態が届かないときに、速度で先へ進めて見せる上限（秒、0〜1）")]
        public float maxExtrapolation = 0.25f;

        [Header("接触（Play 中に再適用できる）")]
        [Tooltip("相手へ寄る速さを消す速さ（1/秒、0 以上）。10 なら 0.1 秒ほどで消す")]
        public float contactStopRate = 10f;

        [Tooltip("重なりの深さあたりの押し返す加速（1/秒²、0 以上）")]
        public float contactPushStrength = 20f;

        [Tooltip("押し返す加速の上限（m/s²、0 以上）。停止中のブレーキの減速より大きいと、無人の車両を押せる")]
        public float contactMaxPushAcceleration = 5f;

        [Header("砲塔・武器（Play 中に再適用できる）")]
        [Tooltip("砲塔の回る速さ（度/秒、0 より大きい）")]
        public float turretTurnRate = 30f;

        [Tooltip("砲身の回る速さ（度/秒、0 より大きい）")]
        public float gunTurnRate = 15f;

        [Tooltip("砲身の上下の下限（度、上が正。-90〜0）")]
        public float gunPitchMin = -10f;

        [Tooltip("砲身の上下の上限（度、上が正。0〜90）")]
        public float gunPitchMax = 20f;

        [Tooltip("弾速（m/s、0 より大きい）")]
        public float shellSpeed = 200f;

        [Tooltip("砲弾に掛かる重力（m/s²、0 以上）")]
        public float shellGravity = 9.81f;

        [Tooltip("砲弾の寿命（秒、0 より大きい）")]
        public float shellLifetime = 3f;

        [Tooltip("装填の時間（秒）。同期の送る間隔より長くする")]
        public float reloadTime = 3f;

        [Header("HP・復活（Play 中に再適用できる）")]
        [Tooltip("最大 HP（1 以上）。整数に四捨五入する。Play 中に変えると、次の復活で最大になる")]
        public float maxHealth = 100f;

        [Tooltip("1 発のダメージ（0 以上）。撃った車両のこの値で、当たった車両の HP を引く。整数に四捨五入する")]
        public float damage = 25f;

        [Tooltip("破壊から復活までの待ち時間（秒、0 以上）")]
        public float respawnDelay = 5f;

        [Header("足回り（生成で反映）")]
        [Tooltip("0 なら転輪のメッシュから求める")]
        public float wheelRadius;

        public float wheelMass = 50f;
        public float suspensionDistance = 0.2f;

        [Tooltip("0 なら質量と転輪の数から求める")]
        public float suspensionSpring;

        [Tooltip("0 なら質量と転輪の数から求める")]
        public float suspensionDamper;

        public float forwardFrictionStiffness = 1f;
        public float sidewaysFrictionStiffness = 1f;

        [Header("演出：輪")]
        [Tooltip("転輪と回すだけの輪を、その側の進んだ距離で回す")]
        public bool animateRoadWheels;

        [Tooltip("回すだけの左の輪（起動輪・誘導輪・上部転輪。元のモデルの中）。WheelCollider は作らない")]
        public Transform[] leftExtraWheels = new Transform[0];

        [Tooltip("回すだけの右の輪（起動輪・誘導輪・上部転輪。元のモデルの中）。WheelCollider は作らない")]
        public Transform[] rightExtraWheels = new Transform[0];

        [Tooltip("左の輪を回すローカルの軸")]
        public Vector3 leftWheelAxis = Vector3.right;

        [Tooltip("右の輪を回すローカルの軸")]
        public Vector3 rightWheelAxis = Vector3.right;

        [Tooltip("左の輪だけ回す向きを逆にする")]
        public bool invertLeftWheels;

        [Tooltip("右の輪だけ回す向きを逆にする")]
        public bool invertRightWheels;

        [Header("演出：履帯")]
        [Tooltip("左の履帯のクリップが動かす SkinnedMeshRenderer（元のモデルの中）。空なら、クリップの対象が 1 つに決まれば使う")]
        public SkinnedMeshRenderer leftTrackTarget;

        [Tooltip("右の履帯のクリップが動かす SkinnedMeshRenderer（元のモデルの中）。空なら、クリップの対象が 1 つに決まれば使う")]
        public SkinnedMeshRenderer rightTrackTarget;

        [Tooltip("左の履帯のクリップ。空なら左の履帯は動かさない")]
        public AnimationClip leftTrackClip;

        [Tooltip("右の履帯のクリップ。空なら右の履帯は動かさない")]
        public AnimationClip rightTrackClip;

        [Tooltip("左の履帯のクリップが 1 周する距離（m）")]
        public float leftTrackCycleMeters = 1f;

        [Tooltip("右の履帯のクリップが 1 周する距離（m）")]
        public float rightTrackCycleMeters = 1f;

        [Header("演出：エンジン音")]
        [Tooltip("エンジン音のループ。空なら鳴らさない")]
        public AudioClip engineLoopClip;

        [Tooltip("負荷が最大になる左右の速さの平均（m/s）")]
        public float engineFullLoadSpeed = 4f;

        public float engineIdlePitch = 0.8f;
        public float engineFullPitch = 1.4f;
        public float engineIdleVolume = 0.2f;
        public float engineFullVolume = 0.8f;

        [Tooltip("負荷の変わり方の時定数（秒）。0 ならすぐに変わる")]
        public float engineResponseSeconds = 0.15f;

        [Header("演出：発射・着弾・破壊")]
        [Tooltip("発射音。空なら鳴らさない")]
        public AudioClip fireClip;

        [Tooltip("砲口の閃光の Prefab。空なら出さない")]
        public GameObject muzzleFlashPrefab;

        [Tooltip("着弾の表示の Prefab。空なら出さない")]
        public GameObject impactEffectPrefab;

        [Tooltip("破壊されている間の表示の Prefab。空なら出さない")]
        public GameObject destroyedEffectPrefab;

        [Tooltip("破壊の瞬間の表示の Prefab。空なら出さない")]
        public GameObject destroyedBurstPrefab;

        [Header("出力")]
        [Tooltip("利用者の Assets の下の .prefab")]
        public string outputPrefabPath = string.Empty;

        [Header("配置（シーンへの配置で書く）")]
        public string placementId = string.Empty;
        public bool hasPlacement;
        public Vector3 placementPosition;
        public Vector3 placementRotation;

        /// <summary>0.7.0 の生成が使う砲塔（要素 0）。要素がなければ null。</summary>
        public YakimaTankTurretEntry FirstTurret => turrets != null && turrets.Length > 0 ? turrets[0] : null;

        /// <summary>
        /// 固定 1 組の欄（要素 0）に書く。要素がなく、どちらも空なら配列を作らない（選び始める前に書かない）。
        /// 2 組目以降と要素 0 の砲口は変えない。
        /// </summary>
        public void SetFirstTurret(Transform turretValue, Transform barrelValue)
        {
            if (turrets == null || turrets.Length == 0)
            {
                if (turretValue == null && barrelValue == null)
                {
                    return;
                }

                turrets = new[] { new YakimaTankTurretEntry() };
            }

            if (turrets[0] == null)
            {
                turrets[0] = new YakimaTankTurretEntry();
            }

            turrets[0].turret = turretValue;
            turrets[0].barrel = barrelValue;
        }

        public void OnBeforeSerialize()
        {
        }

        /// <summary>読み込んだときに今の版へ移す。書き戻しは、利用者が次に保存したとき。</summary>
        public void OnAfterDeserialize()
        {
            schemaVersion = Migrate(schemaVersion);
        }

        // 砲塔の移し方は OnAfterDeserialize に置かない。そこでは Unity の API を呼べず、Editor では空の参照が
        // 「偽の null」のオブジェクトになることがあるので、古いフィールドに参照があるかを C# の null で確かめられない。
        // OnEnable は、読み込み・Reload・複製の後にメインスレッドで呼ばれ、Unity の null の判定が使える。
        private void OnEnable()
        {
            MoveLegacyTurret();
        }

        /// <summary>
        /// 版 6 までの <see cref="turret"/>・<see cref="barrel"/> を、<see cref="turrets"/> の要素 0（砲口は空）へ移し、古いフィールドを空にする。
        /// 移すのは、古いフィールドのどちらかに参照があり、<see cref="turrets"/> が空のときだけ。版の番号では決めない。
        /// 版は OnAfterDeserialize で先に 7 になり、移せずに古いフィールドを残したまま保存したアセットも、次に読んだときに移したいため。
        /// 参照先が消えている（Missing）などで移せないときは、古いフィールドをそのまま残す（検証は「砲塔が 1 つでない」の Error）。
        /// 書き戻しは版と同じく、利用者が次に保存したとき。
        /// </summary>
        internal void MoveLegacyTurret()
        {
            if ((turrets != null && turrets.Length > 0) || (turret == null && barrel == null))
            {
                return;
            }

            turrets = new[] { new YakimaTankTurretEntry { turret = turret, barrel = barrel } };
            turret = null;
            barrel = null;
        }

        /// <summary>
        /// 版 1 → 2（座席と VR の項目）、版 2 → 3（同期の項目）、版 3 → 4（接触の項目）、版 4 → 5（砲塔・武器の項目）、版 5 → 6（HP・復活の項目）、
        /// 版 6 → 7（演出の 25 項目と車両構成の 4 項目）：
        /// 足した項目は、古いアセットに値がないので、読み込みで初期化子の既定値のまま残る。
        /// 前からある値と参照は名前を変えていないので、そのまま読める。版だけを上げればよい。今より新しい版は変えない（検証で Error）。
        /// 版 7 で砲塔のリストへ移した砲塔・砲身だけは、版を上げた後に <see cref="MoveLegacyTurret"/> が移す。
        /// </summary>
        public static int Migrate(int version)
        {
            return version >= 1 && version < CurrentSchemaVersion ? CurrentSchemaVersion : version;
        }
    }

    /// <summary>砲塔のリストの要素。砲塔・武器の数値は要素に入れず、全砲塔で共通にする（設定の本体に置く）。</summary>
    [Serializable]
    public sealed class YakimaTankTurretEntry
    {
        [Tooltip("左右に回す。座席はこの上に付いて行く")]
        public Transform turret;

        [Tooltip("上下に回す。砲塔の下（子孫）にあること。前の端が砲口")]
        public Transform barrel;

        [Tooltip("砲口（任意。砲身の下）。今の版の生成では使わず、砲身の下の名前に Muzzle を含む GameObject か、砲身のメッシュの前の端を砲口にする")]
        public Transform muzzle;
    }

    public enum YakimaTankDriveType
    {
        WheelCollider = 0,
        TrackDirect = 1
    }

    /// <summary>座席の乗員ロールの組。ロールが持つ操作は <see cref="YakimaTankCrewRoleDefinition"/> で決める。</summary>
    [Flags]
    public enum YakimaTankCrewRoles
    {
        Driver = 1,
        Gunner = 2,
        Commander = 4,
        Loader = 8
    }

    /// <summary>ロールが持つ操作。</summary>
    [Flags]
    public enum YakimaTankCrewOperations
    {
        None = 0,
        Drive = 1,
        Aim = 2,
        Fire = 4,
        All = Drive | Aim | Fire
    }

    /// <summary>ロールの定義。操作の項目を設定に持たず、ロールから決める。</summary>
    public static class YakimaTankCrewRoleDefinition
    {
        /// <summary>操縦は走行、砲手は照準と発射を持つ。車長と装填手は、今は操作を持たない。</summary>
        public static YakimaTankCrewOperations Operations(YakimaTankCrewRoles roles)
        {
            YakimaTankCrewOperations operations = YakimaTankCrewOperations.None;
            if ((roles & YakimaTankCrewRoles.Driver) != 0)
            {
                operations |= YakimaTankCrewOperations.Drive;
            }

            if ((roles & YakimaTankCrewRoles.Gunner) != 0)
            {
                operations |= YakimaTankCrewOperations.Aim | YakimaTankCrewOperations.Fire;
            }

            return operations;
        }
    }

    public enum YakimaTankArmorFace
    {
        Front = 0,
        Side = 1,
        Rear = 2,
        Top = 3,
        Bottom = 4
    }

    /// <summary>装甲の要素。今はダメージに使わない。</summary>
    [Serializable]
    public sealed class YakimaTankArmorZone
    {
        [Tooltip("元のモデルの中の部位")]
        public Transform part;

        public YakimaTankArmorFace face;

        public float value;
    }
}
