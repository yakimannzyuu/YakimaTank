using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace Yakimannzyuu.YakimaTank
{
    /// <summary>
    /// 砲弾 1 つ（仕様書 0.5.0 の 1.6）。同期しない。武器の下にあらかじめ作り、使い回す。
    /// 前の位置から次の位置へ、そのフレームに描く車両の姿勢に対して光線で当たりを見る。命中を数えるのは、撃った人のクライアントの砲弾（counting）だけ。
    /// 当たりで止まったら、数えるかによらず、撃った車両の演出の Udon へ着弾の点と法線を渡す（#15）。
    /// </summary>
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class YakimaTankShell : UdonSharpBehaviour
    {
        /// <summary>1 回の光線で見る当たりの数の上限。</summary>
        public const int MaxHits = 16;

        [Header("生成で決まる値")]
        public YakimaTankWeaponSync weapon;
        public Renderer shellRenderer;

        [Header("状態（実行中に変わる）")]
        public bool active;
        public bool counting;
        public float age;

        /// <summary>撃ったときの発射の番号。命中の申告に付ける。</summary>
        public int fireNumber;

        /// <summary>
        /// 撃ったときの、発射元の武器の適用済みの R（#7。自分の発射は武器の番号、ほかの人の発射は受けた状態の番号）。
        /// 手動リセットの境界でこれより新しい R を知ったら止め、命中の申告の前にも比べる（SPEC §6）。同期しない。
        /// </summary>
        public int resetNumber;

        private Vector3 _position;
        private Vector3 _velocity;
        private float[] _distances = new float[MaxHits];
        private bool[] _solids = new bool[MaxHits];
        private bool[] _targets = new bool[MaxHits];
        private YakimaTankHitbox[] _hitboxes = new YakimaTankHitbox[MaxHits];

        private void Start()
        {
            _SetVisible(active);
        }

        /// <summary>撃つ。counting は、撃った人のクライアントの砲弾か（命中を数える）。number は発射の番号、reset は発射元の適用済みの R。</summary>
        public void _Launch(Vector3 position, Vector3 velocity, bool count, int number, int reset)
        {
            active = true;
            counting = count;
            fireNumber = number;
            resetNumber = reset;
            age = 0f;
            _position = position;
            _velocity = velocity;
            transform.position = position;
            _SetVisible(true);
        }

        public void _Stop()
        {
            active = false;
            counting = false;
            _SetVisible(false);
        }

        private void _SetVisible(bool visible)
        {
            if (Utilities.IsValid(shellRenderer))
            {
                shellRenderer.enabled = visible;
            }
        }

        /// <summary>
        /// Update にしない。車両と砲塔の Update より先に走ると、このフレームに描く姿勢でなく、前のフレームの姿勢で当たりを見るため。
        /// </summary>
        private void LateUpdate()
        {
            if (!active || !Utilities.IsValid(weapon))
            {
                return;
            }

            float deltaTime = Time.deltaTime;
            Vector3 next = YakimaTankWeaponSync.ShellPosition(_position, _velocity, weapon.shellGravity, deltaTime);
            Vector3 segment = next - _position;
            float length = segment.magnitude;
            if (length > 0f)
            {
                // 次の物理の更新での反映を待たない。ほかの人の車両と砲塔は Transform で動かすので、待つと、見えている所で当たらず、リセットの前の所で当たる。
                Physics.SyncTransforms();
                RaycastHit[] hits = Physics.RaycastAll(_position, segment / length, length, weapon.shellMask, QueryTriggerInteraction.Collide);
                int count = Mathf.Min(hits.Length, MaxHits);
                for (int index = 0; index < count; index++)
                {
                    Collider hitCollider = hits[index].collider;
                    if (!Utilities.IsValid(hitCollider))
                    {
                        // collider が null の当たりは無視する（#58）。距離を最大にして選ばれないようにする。
                        _distances[index] = float.MaxValue;
                        _solids[index] = false;
                        _targets[index] = false;
                        _hitboxes[index] = null;
                        continue;
                    }

                    bool trigger = hitCollider.isTrigger;
                    YakimaTankHitbox hitbox = trigger ? hitCollider.GetComponent<YakimaTankHitbox>() : null;
                    _distances[index] = hits[index].distance;
                    _solids[index] = !trigger;
                    _targets[index] = Utilities.IsValid(hitbox) && Utilities.IsValid(hitbox.vehicle) && hitbox.vehicle != weapon.vehicleSync;
                    _hitboxes[index] = hitbox;
                }

                int chosen = YakimaTankWeaponSync.ChooseHit(_distances, _solids, _targets, count);
                if (chosen >= 0)
                {
                    if (counting && _targets[chosen])
                    {
                        weapon._OnShellHit(_hitboxes[chosen], fireNumber, resetNumber);
                    }

                    Vector3 point = hits[chosen].point;
                    Vector3 normal = hits[chosen].normal;
                    transform.position = point;
                    _Stop();

                    // 着弾の表示は、申告と停止の後に、採った当たりの点と法線で 1 回だけ出す（#15 SPEC 1.3）。表示が失敗しても、弾は飛び続けない。
                    // 数えない弾（ほかの人の発射）でも出す。寿命切れ・所有権を失った停止（_Stop だけ）からは出さない。
                    YakimaTankVehicleEffects effects = weapon.effects;
                    if (Utilities.IsValid(effects))
                    {
                        effects._PlayImpact(point, normal);
                    }

                    return;
                }
            }

            _velocity = YakimaTankWeaponSync.ShellVelocity(_velocity, weapon.shellGravity, deltaTime);
            _position = next;
            transform.position = next;
            age += deltaTime;
            if (age >= weapon.shellLifetime)
            {
                _Stop();
            }
        }
    }
}
