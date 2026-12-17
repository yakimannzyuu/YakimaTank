using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Yakimannzyuu.YakimaTank.Editor
{
    /// <summary>
    /// 生成を機能別に分ける区分（SPEC 1.3 節の6区分）。実行順はこの並びのとおりで、
    /// 後段の Builder は前段が BuildContext に置いた参照だけを使う。
    /// </summary>
    internal enum YakimaTankBuilderKind
    {
        Model,
        PhysicsAndDrive,
        CrewAndInput,
        GameFeatures,
        Sync,
        Presentation
    }

    /// <summary>
    /// 機能別 Builder の契約。担当する区分、管理対象（削除してよい階層名・パスの接頭辞）、
    /// 生成本体を共通の形で受け渡す。Builder 同士は直接参照し合わず、接続は
    /// <see cref="YakimaTankBuildContext"/> 経由にする。公開範囲は計画型と同じく
    /// Editor アセンブリ内の internal を基本とする。
    /// 6区分すべてを区分ごとの Builder が担う（2A-5 で移行完了）。
    /// </summary>
    internal interface IYakimaTankBuilder
    {
        /// <summary>担当する区分。実行順（<see cref="YakimaTankBuilderKind"/> の並び）で並べる。</summary>
        IReadOnlyList<YakimaTankBuilderKind> Kinds { get; }

        /// <summary>
        /// この Builder が管理する対象（階層名・パスの接頭辞）。削除はこの範囲に限る。
        /// 管理外の子（利用者が足した物、入れ子の Prefab の中）は消さない。
        /// </summary>
        IReadOnlyList<string> ManagedTargets { get; }

        void Build(YakimaTankBuildContext context);
    }

    /// <summary>
    /// 生成中だけ使う参照の集約。設定・計画・出力ルート・記録の受け渡しと、
    /// Builder 間で共有する部品の置き場所を持つ。生成が終われば捨てる。
    /// </summary>
    internal sealed class YakimaTankBuildContext
    {
        internal YakimaTankBuildContext(
            YakimaTankSetupSettingsV0_8 settings,
            YakimaTankGenerationPlan plan,
            GameObject root,
            bool updating,
            SetupResult result)
        {
            Settings = settings;
            Plan = plan;
            Root = root;
            Updating = updating;
            Result = result;
        }

        public YakimaTankSetupSettingsV0_8 Settings { get; }

        /// <summary>実行前に作った計画。実行の可否判定は計画の <see cref="YakimaTankGenerationPlan.CanWrite"/> が正。</summary>
        public YakimaTankGenerationPlan Plan { get; }

        public GameObject Root { get; }

        /// <summary>既存の生成物をその場で更新するか（初回生成なら false）。</summary>
        public bool Updating { get; }

        public SetupResult Result { get; }

        // Builder 間で共有する部品。作った Builder が置き、後段が読む。
        public GameObject ModelInstance { get; set; }
        public Dictionary<Object, Transform> Lookup { get; set; }
        public Transform Turret { get; set; }
        public Transform Barrel { get; set; }
        public Bounds BodyBounds { get; set; }
        public Bounds Box { get; set; }
        public YakimaTankVehicle Vehicle { get; set; }
        public YakimaTankVehicleSync Sync { get; set; }
        public YakimaTankSeat Seat { get; set; }
        public YakimaTankControlState Control { get; set; }
        public YakimaTankWeaponSync Weapon { get; set; }
        public YakimaTankLife Life { get; set; }
        public YakimaTankVehicleEffects Effects { get; set; }

        // 2A-3 でモデル／物理・走行 Builder が置き、後段が読むもの。
        public Rigidbody Body { get; set; }
        public YakimaTankSeat ExistingSeat { get; set; }
        public Func<Transform, Transform> Resolve { get; set; }
        public Func<Transform, Transform> ResolveOptional { get; set; }
        public Transform[] LeftShown { get; set; }
        public Transform[] RightShown { get; set; }
        public List<YakimaTankWheelSpec> LeftWheels { get; set; }
        public List<YakimaTankWheelSpec> RightWheels { get; set; }
        public float WheelCenterHeight { get; set; }
        public BoxCollider BoxCollider { get; set; }
        public bool VehicleCreated { get; set; }
        public bool SyncCreated { get; set; }
        public WheelCollider[] LeftColliders { get; set; }
        public WheelCollider[] RightColliders { get; set; }

        // 2A-4・2A-5 で乗員・入力／ゲーム機能 Builder が置き、後段と接続の共通工程が読むもの。
        public Bounds ModelBounds { get; set; }
        public YakimaTankDesktopInput DesktopInput { get; set; }
        public YakimaTankVRInput VrInput { get; set; }
        public YakimaTankBoarding Boarding { get; set; }
        public YakimaTankShell[] Shells { get; set; }
        public YakimaTankHitbox[] Hitboxes { get; set; }

        /// <summary>作った・変えたものの記録。初回生成では作成として記録する（従来の記録の付け方と同じ）。</summary>
        public void Record(string item, bool created)
        {
            (created || !Updating ? Result.Created : Result.Updated).Add(item);
        }

        /// <summary>除いたものの記録。削除は Builder の管理対象に限る（<see cref="CanRemove"/>）。</summary>
        public void RecordRemoved(string item)
        {
            Result.Removed.Add(item);
        }

        /// <summary>対象が Builder の管理範囲（接頭辞の一致）にあるか。</summary>
        public bool CanRemove(IYakimaTankBuilder builder, string target)
        {
            if (builder == null || string.IsNullOrEmpty(target))
            {
                return false;
            }

            foreach (string managed in builder.ManagedTargets)
            {
                if (target == managed || target.StartsWith(managed + "/", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>車輪の中心と半径（ルートの座標）。モデル区分で決め、物理・走行と表示が使う。</summary>
    internal struct YakimaTankWheelSpec
    {
        public Vector3 Center;
        public float Radius;
    }

    /// <summary>Builder 群の実行順を守って回す共通工程。順序が崩れていたら生成前に止める。</summary>
    internal static class YakimaTankBuildPipeline
    {
        /// <summary>区分の実行順（SPEC 1.3 節）。</summary>
        public static IReadOnlyList<YakimaTankBuilderKind> Order { get; } = new[]
        {
            YakimaTankBuilderKind.Model,
            YakimaTankBuilderKind.PhysicsAndDrive,
            YakimaTankBuilderKind.CrewAndInput,
            YakimaTankBuilderKind.GameFeatures,
            YakimaTankBuilderKind.Sync,
            YakimaTankBuilderKind.Presentation
        };

        internal static void Run(YakimaTankBuildContext context, IReadOnlyList<IYakimaTankBuilder> builders)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            if (builders == null)
            {
                throw new ArgumentNullException(nameof(builders));
            }

            int previous = -1;
            foreach (IYakimaTankBuilder builder in builders)
            {
                if (builder.Kinds == null || builder.Kinds.Count == 0)
                {
                    throw new InvalidOperationException("Builder が担当区分を宣言していません。");
                }

                foreach (YakimaTankBuilderKind kind in builder.Kinds)
                {
                    int index = (int)kind;
                    if (index < previous)
                    {
                        throw new InvalidOperationException(
                            $"Builder の実行順が区分の並びと違います: {kind}");
                    }

                    previous = index;
                }
            }

            foreach (IYakimaTankBuilder builder in builders)
            {
                builder.Build(context);
            }
        }
    }
}
