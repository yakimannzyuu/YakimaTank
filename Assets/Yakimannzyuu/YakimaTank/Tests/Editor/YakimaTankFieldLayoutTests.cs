using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor.Tests
{
    public class YakimaTankFieldLayoutTests
    {
        private const float Tolerance = 0.001f;

        private static string Joined(System.Collections.Generic.IEnumerable<string> problems)
        {
            return string.Join(" / ", problems);
        }

        [Test]
        public void 試走区画の直線と広場は平らで両側の開口から走り込める()
        {
            var layout = YakimaTankFieldLayout.CreateDefault();
            Assert.That(layout.Piece("TrialFloor").Footprint, Is.EqualTo(Rect.MinMaxRect(49, -300, 369, 300)));
            var clear = new[]
            {
                Rect.MinMaxRect(309, -300, 349, 300),
                Rect.MinMaxRect(59, -100, 259, 100),
                Rect.MinMaxRect(35, 24, 309, 48),
                Rect.MinMaxRect(35, -48, 309, -24)
            };
            foreach (Rect area in clear)
            {
                Assert.That(layout.Pieces.Where(p => p.Kind != YakimaTankFieldPieceKind.Floor &&
                    area.Overlaps(p.Footprint)).Select(p => p.Name), Is.Empty);
            }

            Assert.That(layout.Pieces.Count(p => p.Kind == YakimaTankFieldPieceKind.Plateau &&
                p.Size == new Vector3(20, 3, 20)), Is.EqualTo(2));
            var walls = layout.Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Wall).Select(p => p.Footprint).ToArray();
            for (float z = -299.5f; z < 300; z++)
            {
                Assert.That(walls.Count(w => w.Contains(new Vector2(369.5f, z))), Is.EqualTo(1));
                bool gate = Mathf.Abs(z) > 24 && Mathf.Abs(z) < 48;
                Assert.That(walls.Count(w => w.Contains(new Vector2(48.5f, z))), Is.EqualTo(gate ? 0 : 1));
            }
            foreach (int side in new[] { -1, 1 })
            {
                for (float x = 48.5f; x < 370; x++)
                    Assert.That(walls.Count(w => w.Contains(new Vector2(x, side * 300.5f))), Is.EqualTo(1));
                var stations = layout.Marks.Where(m => m.Upright && m.Points[0].z * side > 0)
                    .Select(m => m.Points[0].z * side);
                Assert.That(stations, Is.EqualTo(new float[] { 130, 160, 190, 220, 250 }));
            }
            layout.Piece("TrialEast").Center = new Vector3(330, 1.5f, 0);
            Assert.That(layout.Validate(), Is.Not.Empty);
        }

        [Test]
        public void 既定の配置は確かめで問題が出ない()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.Validate(), Is.Empty, Joined(layout.Validate()));
        }

        [Test]
        public void 走行域は幅96m奥行128mで中央が原点でSpawnは西の外に中心から55m()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.DriveArea.xMin, Is.EqualTo(-48f).Within(Tolerance));
            Assert.That(layout.DriveArea.xMax, Is.EqualTo(48f).Within(Tolerance));
            Assert.That(layout.DriveArea.yMin, Is.EqualTo(-64f).Within(Tolerance));
            Assert.That(layout.DriveArea.yMax, Is.EqualTo(64f).Within(Tolerance));
            Assert.That(layout.Spawn, Is.EqualTo(new Vector2(-55f, 0f)));
            Assert.That(layout.Panel, Is.EqualTo(new Vector2(-55f + YakimaTankResetPanelPlacement.SpawnSideOffset, 0f)), "パネルは Spawn の右 2.5 m（フィールドの +X）");
            Assert.That(layout.FloorArea.Contains(layout.Spawn) && layout.FloorArea.Contains(layout.Panel), Is.True, "Spawn とパネルの下にも床がある");
        }

        [Test]
        public void 両軍3台の開始位置はAが南で北向きBはAの点対称で南向き()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            YakimaTankFieldSlot[] a = layout.Slots.Where(s => s.Team == YakimaTankFieldTeam.A).ToArray();
            YakimaTankFieldSlot[] b = layout.Slots.Where(s => s.Team == YakimaTankFieldTeam.B).ToArray();

            Assert.That(layout.Slots.Count, Is.EqualTo(6));
            Assert.That(a.Select(s => s.Position), Is.EqualTo(new[] { new Vector2(-22f, -48f), new Vector2(0f, -48f), new Vector2(22f, -48f) }));
            Assert.That(a.All(s => Mathf.Abs(s.Yaw) < Tolerance), Is.True, "A は +Z 向き");
            Assert.That(b.Select(s => s.Position), Is.EqualTo(a.Select(s => -s.Position)), "B は中央に対して点対称");
            Assert.That(b.All(s => Mathf.Abs(s.Yaw - 180f) < Tolerance), Is.True, "B は -Z 向き");
        }

        [Test]
        public void 通路はどれも試験車2台分の車幅と2mより広く通さない箱と重ならず狭路は西の島の切れ目()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            float required = 2f * YakimaTankFieldLayout.ReferenceVehicleWidth + 2f;

            Assert.That(YakimaTankFieldLayout.MinPassageWidth, Is.EqualTo(required).Within(Tolerance));
            Assert.That(layout.CheckPassages(), Is.Empty, Joined(layout.CheckPassages()));
            YakimaTankFieldPassage narrowest = layout.Passages.OrderBy(p => Mathf.Min(p.Area.width, p.Area.height)).First();
            Assert.That(narrowest.Name, Is.EqualTo("WestGap"));
            Assert.That(Mathf.Min(narrowest.Area.width, narrowest.Area.height), Is.GreaterThanOrEqualTo(required));
        }

        [Test]
        public void 区切りを通路へずらすと通路の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Piece("Divider_A2").Center += new Vector3(8f, 0f, 0f);

            Assert.That(layout.CheckPassages().Any(p => p.Contains("Divider_A2")), Is.True, Joined(layout.CheckPassages()));
        }

        [Test]
        public void 走行域の外へはみ出す通路は通路の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Passages.Single(p => p.Name == "EastLane").Area = Rect.MinMaxRect(34f, -22f, 49f, 22f);

            Assert.That(layout.CheckPassages().Any(p => p.Contains("EastLane") && p.Contains("外")), Is.True, Joined(layout.CheckPassages()));
        }

        [Test]
        public void 左右のループは中央の直線区間を共有して途切れずにつながる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.Loops.Count, Is.EqualTo(2));
            Assert.That(layout.Loops.All(loop => loop.Contains("CentralStraight")), Is.True);
            Assert.That(layout.Loops[0].Contains("WestLane") && layout.Loops[1].Contains("EastLane"), Is.True, "片側を塞いでも、もう片側のループで往復できる");
            Assert.That(layout.CheckLoops(), Is.Empty, Joined(layout.CheckLoops()));
        }

        [Test]
        public void ループの通路が離れると途切れの問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Passages.Single(p => p.Name == "NorthCross").Area = Rect.MinMaxRect(-48f, 23f, 48f, 37.5f);

            Assert.That(layout.CheckLoops().Any(p => p.Contains("NorthCross")), Is.True, Joined(layout.CheckLoops()));
        }

        [Test]
        public void 開始位置の周りは旋回の範囲に箱がなく床が平ら()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.CheckSlots(), Is.Empty, Joined(layout.CheckSlots()));
        }

        [Test]
        public void 開始位置を壁の近くへ動かすと開始位置の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Slots[0].Position = new Vector2(-45f, -48f);

            Assert.That(layout.CheckSlots().Any(p => p.Contains(layout.Slots[0].Name)), Is.True, Joined(layout.CheckSlots()));
        }

        [Test]
        public void 開始直後は両軍の開始位置どうしを一直線に見通せず中央の直線区間は端から端まで見通せる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.CheckSightLines(), Is.Empty, Joined(layout.CheckSightLines()));
        }

        [Test]
        public void 開始位置の前の区切りを低くすると見通しの問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            foreach (YakimaTankFieldPiece divider in layout.Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Divider))
            {
                divider.Size = new Vector3(divider.Size.x, 1f, divider.Size.z);
                divider.Center = new Vector3(divider.Center.x, 0.5f, divider.Center.z);
            }

            Assert.That(layout.CheckSightLines().Any(p => p.Contains("A1")), Is.True, Joined(layout.CheckSightLines()));
        }

        [Test]
        public void Spawnとパネルは走行域の外にあり開始位置と走路からの射線は仕切りか壁で切れる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.DriveArea.Contains(layout.Spawn) || layout.DriveArea.Contains(layout.Panel), Is.False);
            Assert.That(layout.CheckShelter(), Is.Empty, Joined(layout.CheckShelter()));
        }

        [Test]
        public void 仕切りがなければSpawnへの射線の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Pieces.Remove(layout.Piece("Partition"));

            Assert.That(layout.CheckShelter().Any(p => p.Contains("Spawn")), Is.True, Joined(layout.CheckShelter()));
        }

        [Test]
        public void 歩く道はSpawnから両軍の出入口を通り各開始位置へ壁に当たらずに届き出入口は車両が通れない幅()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.WalkPaths.Count, Is.EqualTo(6), "開始位置ごとに 1 本");
            Assert.That(layout.WalkPaths.All(path => path[0] == layout.Spawn), Is.True);
            Assert.That(layout.WalkPaths.Select(path => path[path.Length - 1]), Is.EquivalentTo(layout.Slots.Select(s => s.Position)));
            Assert.That(YakimaTankFieldLayout.GateWidth, Is.LessThan(YakimaTankFieldLayout.ReferenceVehicleWidth));
            Assert.That(layout.CheckWalkPaths(), Is.Empty, Joined(layout.CheckWalkPaths()));
        }

        [Test]
        public void 出入口を壁でふさぐと歩く道の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            YakimaTankFieldPiece wall = layout.Piece("Wall_West_SouthEnd");
            wall.Center += new Vector3(0f, 0f, YakimaTankFieldLayout.GateWidth);

            Assert.That(layout.CheckWalkPaths().Any(p => p.Contains("Wall_West_SouthEnd")), Is.True, Joined(layout.CheckWalkPaths()));
        }

        [Test]
        public void 盛土は外周の一部で高さ1点5m勾配8度以下で坂の上下の端が床と上面に継ぎ目なくつながる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            YakimaTankFieldPiece top = layout.Pieces.Single(p => p.Name == "Berm_Top");
            YakimaTankFieldPiece[] ramps = layout.Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Ramp && p.Name.StartsWith("Berm_")).ToArray();

            Assert.That(top.Bounds.max.y, Is.EqualTo(1.5f).Within(Tolerance));
            Assert.That(top.Footprint.xMax, Is.EqualTo(layout.DriveArea.xMax).Within(Tolerance), "外周の壁に沿う");
            Assert.That(ramps.Length, Is.EqualTo(2));
            Assert.That(ramps.All(r => Mathf.Abs(r.Pitch) <= YakimaTankFieldLayout.BermSlope + Tolerance), Is.True);
            Assert.That(layout.CheckBerm(), Is.Empty, Joined(layout.CheckBerm()));
        }

        [Test]
        public void 坂がずれて段ができると継ぎ目の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Piece("Berm_South").Center += new Vector3(0f, 0.05f, 0f);

            Assert.That(layout.CheckBerm().Any(p => p.Contains("Berm_South")), Is.True, Joined(layout.CheckBerm()));
        }

        [Test]
        public void 箱は南北の鏡像で両軍に対称()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();

            Assert.That(layout.CheckSymmetry(), Is.Empty, Joined(layout.CheckSymmetry()));
        }

        [Test]
        public void 片側だけ遮蔽物を動かすと対称の問題になる()
        {
            YakimaTankFieldLayout layout = YakimaTankFieldLayout.CreateDefault();
            layout.Piece("Cover_West_North").Center += new Vector3(1f, 0f, 0f);

            Assert.That(layout.CheckSymmetry().Any(p => p.Contains("Cover_West_North")), Is.True, Joined(layout.CheckSymmetry()));
        }
    }
}
