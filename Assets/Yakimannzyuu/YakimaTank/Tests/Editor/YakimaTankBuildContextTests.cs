using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    /// <summary>BuildContext と Builder の契約（2A-2）。実行順・記録・削除の管理範囲を固定する。</summary>
    public class YakimaTankBuildContextTests
    {
        private sealed class StubBuilder : IYakimaTankBuilder
        {
            private readonly Action<YakimaTankBuildContext> _build;

            internal StubBuilder(
                YakimaTankBuilderKind[] kinds,
                string[] managedTargets = null,
                Action<YakimaTankBuildContext> build = null)
            {
                Kinds = kinds;
                ManagedTargets = managedTargets ?? new string[0];
                _build = build;
            }

            public IReadOnlyList<YakimaTankBuilderKind> Kinds { get; }
            public IReadOnlyList<string> ManagedTargets { get; }

            public void Build(YakimaTankBuildContext context)
            {
                _build?.Invoke(context);
            }
        }

        private static YakimaTankBuildContext Context(bool updating)
        {
            return new YakimaTankBuildContext(
                settings: null, plan: null, root: null, updating: updating, result: new SetupResult());
        }

        [Test]
        public void 区分の実行順はSPECの6区分の並びになる()
        {
            Assert.That(YakimaTankBuildPipeline.Order, Is.EqualTo(new[]
            {
                YakimaTankBuilderKind.Model,
                YakimaTankBuilderKind.PhysicsAndDrive,
                YakimaTankBuilderKind.CrewAndInput,
                YakimaTankBuilderKind.GameFeatures,
                YakimaTankBuilderKind.Sync,
                YakimaTankBuilderKind.Presentation
            }));
        }

        [Test]
        public void Builderは区分の並び順に実行される()
        {
            var ran = new List<YakimaTankBuilderKind>();
            var builders = new IYakimaTankBuilder[]
            {
                new StubBuilder(new[] { YakimaTankBuilderKind.Model },
                    build: _ => ran.Add(YakimaTankBuilderKind.Model)),
                new StubBuilder(new[]
                    {
                        YakimaTankBuilderKind.CrewAndInput,
                        YakimaTankBuilderKind.GameFeatures
                    },
                    build: _ => ran.Add(YakimaTankBuilderKind.CrewAndInput)),
                new StubBuilder(new[] { YakimaTankBuilderKind.Presentation },
                    build: _ => ran.Add(YakimaTankBuilderKind.Presentation))
            };

            YakimaTankBuildPipeline.Run(Context(updating: false), builders);

            Assert.That(ran, Is.EqualTo(new[]
            {
                YakimaTankBuilderKind.Model,
                YakimaTankBuilderKind.CrewAndInput,
                YakimaTankBuilderKind.Presentation
            }));
        }

        [Test]
        public void 実行順が崩れたBuilder群は生成前に止まる()
        {
            bool ran = false;
            var builders = new IYakimaTankBuilder[]
            {
                new StubBuilder(new[] { YakimaTankBuilderKind.Sync }, build: _ => ran = true),
                new StubBuilder(new[] { YakimaTankBuilderKind.Model }, build: _ => ran = true)
            };

            Assert.Throws<InvalidOperationException>(
                () => YakimaTankBuildPipeline.Run(Context(updating: false), builders));
            Assert.That(ran, Is.False, "順序が崩れているのに Builder が実行された");
        }

        [Test]
        public void 記録は初回生成では作成更新では作成と更新に分かれる()
        {
            YakimaTankBuildContext first = Context(updating: false);
            first.Record("Model", created: false);
            Assert.That(first.Result.Created, Is.EqualTo(new[] { "Model" }));
            Assert.That(first.Result.Updated, Is.Empty);

            YakimaTankBuildContext update = Context(updating: true);
            update.Record("Model", created: false);
            update.Record("Weapon", created: true);
            update.RecordRemoved("Weapon/Shells/Shell9");
            Assert.That(update.Result.Updated, Is.EqualTo(new[] { "Model" }));
            Assert.That(update.Result.Created, Is.EqualTo(new[] { "Weapon" }));
            Assert.That(update.Result.Removed, Is.EqualTo(new[] { "Weapon/Shells/Shell9" }));
        }

        [Test]
        public void 削除はBuilderの管理対象に限る()
        {
            YakimaTankBuildContext context = Context(updating: true);
            var builder = new StubBuilder(
                new[] { YakimaTankBuilderKind.GameFeatures },
                managedTargets: new[] { "Weapon", "Hitbox" });

            Assert.That(context.CanRemove(builder, "Weapon"), Is.True);
            Assert.That(context.CanRemove(builder, "Weapon/Shells/Shell9"), Is.True);
            Assert.That(context.CanRemove(builder, "Hitbox"), Is.True);
            Assert.That(context.CanRemove(builder, "Weaponry"), Is.False,
                "名前が似ているだけの管理外を消せることになっている");
            Assert.That(context.CanRemove(builder, "Model"), Is.False);
            Assert.That(context.CanRemove(builder, null), Is.False);
        }

        [Test]
        public void 生成のBuilder群は6区分を区分ごとに担い移行用はない()
        {
            IReadOnlyList<IYakimaTankBuilder> builders = YakimaTankSetupService.CreateBuilders();

            Assert.That(builders.Select(b => b.Kinds.ToArray()).ToArray(), Is.EqualTo(new[]
            {
                new[] { YakimaTankBuilderKind.Model },
                new[] { YakimaTankBuilderKind.PhysicsAndDrive },
                new[] { YakimaTankBuilderKind.CrewAndInput },
                new[] { YakimaTankBuilderKind.GameFeatures },
                new[] { YakimaTankBuilderKind.Sync },
                new[] { YakimaTankBuilderKind.Presentation }
            }));

            // 管理対象は Builder 間で重ならず、移行前の生成物全体を覆う。
            string[] managed = builders.SelectMany(b => b.ManagedTargets).ToArray();
            Assert.That(managed.Distinct().Count(), Is.EqualTo(managed.Length),
                "管理対象が Builder 間で重なっている");
            Assert.That(managed, Is.EquivalentTo(new[]
            {
                YakimaTankSetupService.ModelName,
                YakimaTankSetupService.CollidersName,
                YakimaTankSetupService.WheelsName,
                YakimaTankSetupService.ControlsName,
                YakimaTankSetupService.BoardingName,
                YakimaTankSetupService.SeatName,
                YakimaTankSetupService.SeatAnchorName,
                YakimaTankSetupService.WeaponName,
                YakimaTankSetupService.MuzzleName,
                YakimaTankSetupService.HitboxName,
                YakimaTankSetupService.TurretHitboxName,
                YakimaTankSetupService.HealthBarName,
                YakimaTankSetupService.EffectsName,
                YakimaTankSetupService.TrackAnimatorName
            }));
            Assert.That(builders[0].ManagedTargets,
                Is.EqualTo(new[] { YakimaTankSetupService.ModelName }));
            Assert.That(builders[1].ManagedTargets, Is.EqualTo(new[]
            {
                YakimaTankSetupService.CollidersName,
                YakimaTankSetupService.WheelsName
            }));
            Assert.That(builders[2].ManagedTargets, Is.EqualTo(new[]
            {
                YakimaTankSetupService.ControlsName,
                YakimaTankSetupService.BoardingName,
                YakimaTankSetupService.SeatName,
                YakimaTankSetupService.SeatAnchorName
            }));
            Assert.That(builders[3].ManagedTargets, Is.EqualTo(new[]
            {
                YakimaTankSetupService.WeaponName,
                YakimaTankSetupService.MuzzleName,
                YakimaTankSetupService.HitboxName,
                YakimaTankSetupService.TurretHitboxName,
                YakimaTankSetupService.HealthBarName
            }));
            // 同期部品はルートにあり、管理対象の階層はない。
            Assert.That(builders[4].ManagedTargets, Is.Empty);
            Assert.That(builders[5].ManagedTargets, Is.EqualTo(new[]
            {
                YakimaTankSetupService.EffectsName,
                YakimaTankSetupService.TrackAnimatorName
            }));
        }
    }
}
