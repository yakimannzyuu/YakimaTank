using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Yakimannzyuu.YakimaTank.Editor
{
    public enum YakimaTankFieldPieceKind
    {
        Floor,
        Wall,
        Partition,
        Cover,
        Divider,
        Ramp,
        Plateau
    }

    public enum YakimaTankFieldTeam
    {
        A,
        B
    }

    /// <summary>フィールドの箱 1 個。座標はフィールドの座標（中央が原点、長手が Z、床の上面が y = 0）。</summary>
    public sealed class YakimaTankFieldPiece
    {
        public string Name;
        public YakimaTankFieldPieceKind Kind;
        public Vector3 Center;
        public Vector3 Size;

        /// <summary>X 軸まわりの傾き（度。Unity の Euler と同じ向きで、負なら +Z へ上る）。坂だけが使う。</summary>
        public float Pitch;

        /// <summary>車両も砲弾も通さない箱（壁・仕切り・遮蔽物・区切り）。床と盛土は上を走れる。</summary>
        public bool Blocks => Kind == YakimaTankFieldPieceKind.Wall || Kind == YakimaTankFieldPieceKind.Partition ||
                              Kind == YakimaTankFieldPieceKind.Cover || Kind == YakimaTankFieldPieceKind.Divider;

        public Quaternion Rotation => Quaternion.Euler(Pitch, 0f, 0f);

        /// <summary>上から見た範囲（x がフィールドの X、y がフィールドの Z）。</summary>
        public Rect Footprint
        {
            get
            {
                Bounds bounds = Bounds;
                return Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);
            }
        }

        /// <summary>傾けた後の箱を囲む軸平行の範囲（フィールドの座標）。</summary>
        public Bounds Bounds
        {
            get
            {
                float radians = Pitch * Mathf.Deg2Rad;
                float cos = Mathf.Abs(Mathf.Cos(radians));
                float sin = Mathf.Abs(Mathf.Sin(radians));
                return new Bounds(Center, new Vector3(Size.x, Size.y * cos + Size.z * sin, Size.z * cos + Size.y * sin));
            }
        }

        /// <summary>坂の上面の、Z の向きの両端（下の端と上の端）。点の x は Z、y は高さ。</summary>
        public void RampEnds(out Vector2 low, out Vector2 high)
        {
            Vector3 top = Center + Rotation * Vector3.up * (Size.y * 0.5f);
            Vector3 along = Rotation * Vector3.forward * (Size.z * 0.5f);
            Vector3 a = top - along;
            Vector3 b = top + along;
            low = a.y <= b.y ? new Vector2(a.z, a.y) : new Vector2(b.z, b.y);
            high = a.y <= b.y ? new Vector2(b.z, b.y) : new Vector2(a.z, a.y);
        }
    }

    /// <summary>車両が通る区間。幅と、ほかの区間とのつながりを確かめる。Area の x はフィールドの X、y は Z。</summary>
    public sealed class YakimaTankFieldPassage
    {
        public string Name;
        public Rect Area;
    }

    /// <summary>開始予定位置（F2 で車両を置く所）。Position の x はフィールドの X、y は Z。Yaw は +Z から右回りの度。</summary>
    public sealed class YakimaTankFieldSlot
    {
        public string Name;
        public YakimaTankFieldTeam Team;
        public Vector2 Position;
        public float Yaw;
    }

    /// <summary>
    /// 6 台対戦フィールドの配置（#6 SPEC §1 の初回値）。数値は試走で直すので、ここに集めて定数にする。
    /// 形は軸平行の箱と、X 軸まわりに傾けた坂だけにする（公開の簡易形状で再現でき、見た目と当たり判定が同じ箱になる）。
    /// フィールドの座標は、最初の Spawn の右を +X、前を +Z にとり、Spawn は (-<see cref="SpawnDistance"/>, 0) にある。
    /// </summary>
    public sealed class YakimaTankFieldLayout
    {
        /// <summary>走行域の幅（X）と奥行（Z）（m）。</summary>
        public const float DriveWidth = 96f;
        public const float DriveLength = 128f;

        /// <summary>走行域の中心から Spawn まで（m）。Spawn は西（-X）の外に立つ。</summary>
        public const float SpawnDistance = 55f;

        /// <summary>
        /// 床の上面を Spawn より上げる高さ（m）。既存の床（管理の外）と同じ高さにすると面がちらつく。
        /// 2 cm なら、車両の初回の位置（転輪の下に 5 cm の隙間）より低く、歩いても段に気づかない。
        /// </summary>
        public const float FloorLift = 0.02f;

        public const float FloorThickness = 1f;

        /// <summary>西の壁の外の、徒歩の通路と管理区画の幅（m）。</summary>
        public const float WalkStripWidth = 16f;

        /// <summary>徒歩の通路の線を、西の壁の外面から離す距離（m）。</summary>
        public const float WalkLaneOffset = 2f;

        public const float WallThickness = 1f;
        public const float WallHeight = 3f;

        /// <summary>Spawn の前の仕切り（管理区画を守る背のある壁）の高さと、Z の向きの半分の長さ（m）。</summary>
        public const float PartitionHeight = 5f;
        public const float PartitionHalfLength = 12f;

        /// <summary>両軍の出入口（西の壁の切れ目）の幅と Z（m）。車両が通れない幅にして、車両を徒歩の通路へ出さない。</summary>
        public const float GateWidth = 2f;
        public const float GateZ = 52f;

        /// <summary>開始予定位置の X（左右）と Z（m）。A は -Z の側、B は中央に対して点対称。</summary>
        public const float StartX = 22f;
        public const float StartZ = 48f;

        /// <summary>開始予定位置の周りの、箱を置かない半径（m）。車体と砲身の占有範囲と、出発時の旋回の範囲。</summary>
        public const float StartClearRadius = 6f;

        /// <summary>開始予定位置の前の低い区切り（m）。見通しを切る高さで、遮蔽物よりは低い。</summary>
        public const float DividerDistance = 10f;
        public const float DividerWidth = 10f;
        public const float DividerDepth = 1f;
        public const float DividerHeight = 2.5f;

        /// <summary>中央の遮蔽物（左右の島）の X の内側と外側、Z の向きの半分の長さ、高さ（m）。</summary>
        public const float IslandInnerX = 14f;
        public const float IslandOuterX = 34f;
        public const float IslandHalfLength = 22f;
        public const float CoverHeight = 4f;

        /// <summary>西の島の切れ目（狭路）の幅（m）。</summary>
        public const float WestGapWidth = 10f;

        /// <summary>東の直壁の長さ（m）。島の切れ目をふさぎ、中央の側に待避の広場を作る。</summary>
        public const float StraightWallLength = 18f;

        /// <summary>盛土の高さ（m）・坂の勾配（度）・上面の長さ（m）・坂の板の厚さ（m）。</summary>
        public const float BermHeight = 1.5f;
        public const float BermSlope = 8f;
        public const float BermTopLength = 6f;
        public const float RampThickness = 0.5f;

        /// <summary>試験車の車幅の初回値（m）。通路の有効幅は、この 2 台分と 2 m 以上にする。</summary>
        public const float ReferenceVehicleWidth = 3.8f;
        public const float MinPassageWidth = 2f * ReferenceVehicleWidth + 2f;

        /// <summary>見通しを確かめる高さ（砲と目の高さの目安）と、人の頭の高さ（m）。</summary>
        public const float SightHeight = 2f;
        public const float HeadHeight = 1.6f;

        /// <summary>歩く人の半径（m）。</summary>
        public const float PedestrianRadius = 0.4f;

        /// <summary>パネルの板の半分の幅（m）。歩く道がパネルに当たらないことを確かめる。</summary>
        public const float PanelHalfWidth = 0.8f;

        private const float Epsilon = 0.001f;

        public readonly List<YakimaTankFieldPiece> Pieces = new List<YakimaTankFieldPiece>();
        public readonly List<YakimaTankFieldPassage> Passages = new List<YakimaTankFieldPassage>();

        /// <summary>閉じた周回路（区間の名前の並び。最後は最初へつながる）。</summary>
        public readonly List<string[]> Loops = new List<string[]>();

        /// <summary>開いた道（開始位置からループへ、近道、待避の広場）。</summary>
        public readonly List<string[]> Routes = new List<string[]>();

        public readonly List<YakimaTankFieldSlot> Slots = new List<YakimaTankFieldSlot>();

        /// <summary>Spawn から各開始位置までの歩く道（折れ線）。</summary>
        public readonly List<Vector2[]> WalkPaths = new List<Vector2[]>();

        public Rect DriveArea;
        public Rect FloorArea;
        public Vector2 Spawn;
        public Vector2 Panel;

        internal sealed class Mark
        {
            public string Name;
            public Vector3[] Points;
            public float Width;
            public bool Loop;
            public bool Upright;
            public Color Color;
        }

        internal readonly List<Mark> Marks = new List<Mark>();

        public static YakimaTankFieldLayout CreateDefault()
        {
            var layout = CreateLegacy();
            layout.AddTrialArea();
            return layout;
        }

        // 旧版と一致するシーンだけを自動で移行するため、旧配置も再現できるようにする。
        internal static YakimaTankFieldLayout CreateLegacy()
        {
            const float w = DriveWidth * 0.5f;
            const float l = DriveLength * 0.5f;
            const float t = WallThickness;
            var layout = new YakimaTankFieldLayout
            {
                DriveArea = Rect.MinMaxRect(-w, -l, w, l),
                FloorArea = Rect.MinMaxRect(-w - t - WalkStripWidth, -l - t, w + t, l + t),
                Spawn = new Vector2(-SpawnDistance, 0f)
            };
            layout.Panel = layout.Spawn + new Vector2(YakimaTankResetPanelPlacement.SpawnSideOffset, 0f);

            // 床は走行域・外周の壁・西の徒歩通路の下を 1 枚で覆う。分けると継ぎ目で車両が跳ねる。
            Rect floor = layout.FloorArea;
            layout.Box("Floor", YakimaTankFieldPieceKind.Floor, floor.xMin, floor.xMax, floor.yMin, floor.yMax, -FloorThickness, 0f);

            layout.Box("Wall_South", YakimaTankFieldPieceKind.Wall, -w - t, w + t, -l - t, -l, 0f, WallHeight);
            layout.Box("Wall_North", YakimaTankFieldPieceKind.Wall, -w - t, w + t, l, l + t, 0f, WallHeight);
            layout.Box("Wall_East", YakimaTankFieldPieceKind.Wall, w, w + t, -l, l, 0f, WallHeight);

            // 西の壁は両軍の出入口で切り、Spawn の前だけ背の高い仕切りにする。
            const float gateLow = GateZ - GateWidth * 0.5f;
            const float gateHigh = GateZ + GateWidth * 0.5f;
            layout.Box("Wall_West_SouthEnd", YakimaTankFieldPieceKind.Wall, -w - t, -w, -l, -gateHigh, 0f, WallHeight);
            layout.Box("Wall_West_South", YakimaTankFieldPieceKind.Wall, -w - t, -w, -gateLow, -PartitionHalfLength, 0f, WallHeight);
            layout.Box("Partition", YakimaTankFieldPieceKind.Partition, -w - t, -w, -PartitionHalfLength, PartitionHalfLength, 0f, PartitionHeight);
            layout.Box("Wall_West_North", YakimaTankFieldPieceKind.Wall, -w - t, -w, PartitionHalfLength, gateLow, 0f, WallHeight);
            layout.Box("Wall_West_NorthEnd", YakimaTankFieldPieceKind.Wall, -w - t, -w, gateHigh, l, 0f, WallHeight);

            // 中央の途切れた遮蔽物。西の島は真ん中を狭路として空け、東の島は直壁でつないで中央の側に待避の広場を残す。
            const float westGap = WestGapWidth * 0.5f;
            const float straight = StraightWallLength * 0.5f;
            layout.Box("Cover_West_South", YakimaTankFieldPieceKind.Cover, -IslandOuterX, -IslandInnerX, -IslandHalfLength, -westGap, 0f, CoverHeight);
            layout.Box("Cover_West_North", YakimaTankFieldPieceKind.Cover, -IslandOuterX, -IslandInnerX, westGap, IslandHalfLength, 0f, CoverHeight);
            layout.Box("Cover_East_South", YakimaTankFieldPieceKind.Cover, IslandInnerX, IslandOuterX, -IslandHalfLength, -straight, 0f, CoverHeight);
            layout.Box("Cover_East_North", YakimaTankFieldPieceKind.Cover, IslandInnerX, IslandOuterX, straight, IslandHalfLength, 0f, CoverHeight);
            layout.Box("StraightWall", YakimaTankFieldPieceKind.Wall, IslandOuterX - t, IslandOuterX, -straight, straight, 0f, CoverHeight);

            // 開始予定位置と、その前の低い区切り。B は A の点対称（1 番どうしが向かい合わない並び）。
            float[] xs = { -StartX, 0f, StartX };
            for (int i = 0; i < xs.Length; i++)
            {
                layout.Slots.Add(new YakimaTankFieldSlot { Name = "A" + (i + 1), Team = YakimaTankFieldTeam.A, Position = new Vector2(xs[i], -StartZ), Yaw = 0f });
            }

            for (int i = 0; i < xs.Length; i++)
            {
                layout.Slots.Add(new YakimaTankFieldSlot { Name = "B" + (i + 1), Team = YakimaTankFieldTeam.B, Position = new Vector2(-xs[i], StartZ), Yaw = 180f });
            }

            foreach (YakimaTankFieldSlot slot in layout.Slots)
            {
                float forward = slot.Team == YakimaTankFieldTeam.A ? 1f : -1f;
                float z = slot.Position.y + forward * DividerDistance;
                layout.Box("Divider_" + slot.Name, YakimaTankFieldPieceKind.Divider, slot.Position.x - DividerWidth * 0.5f, slot.Position.x + DividerWidth * 0.5f,
                    z - DividerDepth * 0.5f, z + DividerDepth * 0.5f, 0f, DividerHeight);
            }

            // 盛土は東の外周の通路に置く。両側が壁なので、上から横へ落ちない。平坦な迂回路は西のループと中央。
            const float half = BermTopLength * 0.5f;
            float run = BermHeight / Mathf.Tan(BermSlope * Mathf.Deg2Rad);
            layout.Box("Berm_Top", YakimaTankFieldPieceKind.Plateau, IslandOuterX, w, -half, half, 0f, BermHeight);
            layout.Ramp("Berm_South", IslandOuterX, w, -half - run, -half);
            layout.Ramp("Berm_North", IslandOuterX, w, half + run, half);

            const float dividerNear = StartZ - DividerDistance - DividerDepth * 0.5f;
            const float dividerFar = StartZ - DividerDistance + DividerDepth * 0.5f;
            layout.Passage("WestLane", -w, -IslandOuterX, -IslandHalfLength, IslandHalfLength);
            layout.Passage("CentralStraight", -IslandInnerX, IslandInnerX, -IslandHalfLength, IslandHalfLength);
            layout.Passage("EastLane", IslandOuterX, w, -IslandHalfLength, IslandHalfLength);
            layout.Passage("WestGap", -IslandOuterX, -IslandInnerX, -westGap, westGap);
            layout.Passage("Plaza", IslandInnerX, IslandOuterX - t, -straight, straight);
            layout.Passage("SouthCross", -w, w, -dividerNear, -IslandHalfLength);
            layout.Passage("NorthCross", -w, w, IslandHalfLength, dividerNear);
            layout.Passage("SouthStart", -w, w, -l, -dividerFar);
            layout.Passage("NorthStart", -w, w, dividerFar, l);

            // 区切りの間の抜け道。奥行は区切りの前後を含めて、幅の確かめが区切りの厚さで止まらないようにする。
            float[] edges = { -w, -StartX - DividerWidth * 0.5f, -StartX + DividerWidth * 0.5f, -DividerWidth * 0.5f, DividerWidth * 0.5f,
                StartX - DividerWidth * 0.5f, StartX + DividerWidth * 0.5f, w };
            const float dividerZ = StartZ - DividerDistance;
            const float gapDepth = 12f;
            for (int k = 0; k < 4; k++)
            {
                layout.Passage("SouthGap" + (k + 1), edges[k * 2], edges[k * 2 + 1], -dividerZ - gapDepth * 0.5f, -dividerZ + gapDepth * 0.5f);
                layout.Passage("NorthGap" + (k + 1), edges[k * 2], edges[k * 2 + 1], dividerZ - gapDepth * 0.5f, dividerZ + gapDepth * 0.5f);
            }

            layout.Loops.Add(new[] { "WestLane", "NorthCross", "CentralStraight", "SouthCross" });
            layout.Loops.Add(new[] { "EastLane", "NorthCross", "CentralStraight", "SouthCross" });
            for (int k = 1; k <= 4; k++)
            {
                layout.Routes.Add(new[] { "SouthStart", "SouthGap" + k, "SouthCross" });
                layout.Routes.Add(new[] { "NorthStart", "NorthGap" + k, "NorthCross" });
            }

            layout.Routes.Add(new[] { "WestLane", "WestGap", "CentralStraight" });
            layout.Routes.Add(new[] { "CentralStraight", "Plaza" });

            // 歩く道：Spawn から西の壁の外を通り、自軍の出入口から入って各開始位置へ。
            const float walkX = -w - t - WalkLaneOffset;
            foreach (YakimaTankFieldSlot slot in layout.Slots)
            {
                float side = slot.Team == YakimaTankFieldTeam.A ? -1f : 1f;
                layout.WalkPaths.Add(new[]
                {
                    layout.Spawn,
                    new Vector2(walkX, side * PanelHalfWidth * 4f),
                    new Vector2(walkX, side * GateZ),
                    new Vector2(-w + WalkLaneOffset, side * GateZ),
                    slot.Position
                });
            }

            return layout;
        }

        private void AddTrialArea()
        {
            const float west = DriveWidth / 2 + WallThickness;
            const float east = west + 320;
            const float length = 300;
            const float height = 3;
            float run = height / Mathf.Tan(BermSlope * Mathf.Deg2Rad);
            Piece("Wall_East").Size.z = 48;
            Box("TrialFloor", YakimaTankFieldPieceKind.Floor, west, east, -length, length, -FloorThickness, 0);
            Box("TrialEast", YakimaTankFieldPieceKind.Wall, east, east + WallThickness, -length, length, 0, WallHeight);

            var blue = new Color32(6, 46, 107, 255);
            var orange = new Color32(242, 71, 6, 255);
            foreach (int side in new[] { -1, 1 })
            {
                string end = side < 0 ? "South" : "North";
                float edge = side * length;
                Box("TrialWest_" + end, YakimaTankFieldPieceKind.Wall, west - WallThickness, west,
                    side < 0 ? -length : 65, side < 0 ? -65 : length, 0, WallHeight);
                // 64〜65 m は既存の南北端の壁がふさぐ。
                Box("TrialGate_" + end, YakimaTankFieldPieceKind.Wall, west - WallThickness, west,
                    side < 0 ? -64 : 48, side < 0 ? -48 : 64, 0, WallHeight);
                Box("TrialEnd_" + end, YakimaTankFieldPieceKind.Wall, west - WallThickness, east + WallThickness,
                    edge - (side < 0 ? WallThickness : 0), edge + (side > 0 ? WallThickness : 0), 0, WallHeight);
                float z = side * 150;
                Box("Hill_" + end, YakimaTankFieldPieceKind.Plateau, 274, 294, z - 10, z + 10, 0, height);
                Ramp("Approach_" + end, 274, 294, z - 10 - run, z - 10, height);
                Ramp("Exit_" + end, 274, 294, z + 10 + run, z + 10, height);
                for (int i = 0; i < 5; i++)
                {
                    float station = side * (130 + i * 30);
                    // 立体の目印は車両から見え、接触しても挙動に干渉しない。
                    Line($"Slalom_{end}_{i}", orange, 1.2f, new Vector3(159, 0, station), new Vector3(159, 3, station)).Upright = true;
                }
                float x = 329 + side * 20;
                Line("Lane_" + end, blue, 0.35f, Road(x, -250), Road(x, 250));
            }

            for (int radius = 25; radius <= 75; radius += 25)
            {
                var circle = new Vector3[128];
                for (int i = 0; i < circle.Length; i++)
                {
                    float angle = 2 * Mathf.PI * i / circle.Length;
                    circle[i] = Road(159 + radius * Mathf.Cos(angle), radius * Mathf.Sin(angle));
                }
                Line("Turn_" + radius, blue, 0.45f, circle).Loop = true;
            }

            for (int distance = 0; distance <= 500; distance += 50)
            {
                float z = distance - 250;
                bool major = distance % 100 == 0;
                Line("Distance_" + distance, major ? orange : blue, major ? 0.8f : 0.4f, Road(309, z), Road(349, z));
            }
        }

        private static Vector3 Road(float x, float z) => new Vector3(x, 0.025f, z);

        private Mark Line(string name, Color color, float width, params Vector3[] points)
        {
            var mark = new Mark { Name = name, Color = color, Width = width, Points = points };
            Marks.Add(mark);
            return mark;
        }

        private IEnumerable<string> CheckTrialArea()
        {
            if (Marks.Count == 0) yield break;
            var clear = new[]
            {
                Rect.MinMaxRect(309, -300, 349, 300),
                Rect.MinMaxRect(59, -100, 259, 100),
                Rect.MinMaxRect(35, 24, 349, 48),
                Rect.MinMaxRect(35, -48, 349, -24)
            };
            foreach (var piece in Pieces.Where(p => p.Kind != YakimaTankFieldPieceKind.Floor))
            {
                if (clear.Any(area => area.Overlaps(piece.Footprint)))
                    yield return piece.Name + " が試走用の平地か出入口に重なっています。";
            }
        }

        public YakimaTankFieldPiece Piece(string name)
        {
            return Pieces.FirstOrDefault(p => p.Name == name);
        }

        /// <summary>すべての確かめ。空なら、この配置で作ってよい。</summary>
        public List<string> Validate()
        {
            return CheckPassages().Concat(CheckLoops()).Concat(CheckSlots()).Concat(CheckSightLines()).Concat(CheckShelter())
                .Concat(CheckWalkPaths()).Concat(CheckBerm()).Concat(CheckSymmetry()).Concat(CheckTrialArea()).ToList();
        }

        /// <summary>通路の幅が試験車 2 台分と 2 m 以上で、通さない箱が通路に入り込んでいない。</summary>
        public List<string> CheckPassages()
        {
            var problems = new List<string>();
            foreach (YakimaTankFieldPassage passage in Passages)
            {
                float width = Mathf.Min(passage.Area.width, passage.Area.height);
                if (width < MinPassageWidth - Epsilon)
                {
                    problems.Add($"通路 {passage.Name} の幅 {width:F1} m が {MinPassageWidth:F1} m より狭い");
                }

                // Rect.Contains は最大の辺を含まないので、走行域の辺に沿う通路を外と数えてしまう。
                if (!Inside(DriveArea, passage.Area))
                {
                    problems.Add($"通路 {passage.Name} が走行域の外へ出ている");
                }

                foreach (YakimaTankFieldPiece piece in Pieces.Where(p => p.Blocks && Overlaps(p.Footprint, passage.Area)))
                {
                    problems.Add($"{piece.Name} が通路 {passage.Name} をふさいでいる");
                }
            }

            return problems;
        }

        /// <summary>ループと道の区間が、隣どうし通路の幅以上の口でつながる。</summary>
        public List<string> CheckLoops()
        {
            var problems = new List<string>();
            foreach (string[] loop in Loops)
            {
                for (int i = 0; i < loop.Length; i++)
                {
                    CheckConnection(loop[i], loop[(i + 1) % loop.Length], problems);
                }
            }

            foreach (string[] route in Routes)
            {
                for (int i = 0; i + 1 < route.Length; i++)
                {
                    CheckConnection(route[i], route[i + 1], problems);
                }
            }

            return problems;
        }

        /// <summary>開始予定位置が走行域の内の平らな床にあり、旋回の範囲に箱（盛土を含む）がない。</summary>
        public List<string> CheckSlots()
        {
            var problems = new List<string>();
            Rect inner = Rect.MinMaxRect(DriveArea.xMin + StartClearRadius, DriveArea.yMin + StartClearRadius,
                DriveArea.xMax - StartClearRadius, DriveArea.yMax - StartClearRadius);
            foreach (YakimaTankFieldSlot slot in Slots)
            {
                if (!inner.Contains(slot.Position))
                {
                    problems.Add($"開始位置 {slot.Name} の旋回の範囲が走行域の外へ出ている");
                }

                foreach (YakimaTankFieldPiece piece in Pieces.Where(p => p.Kind != YakimaTankFieldPieceKind.Floor))
                {
                    if (Distance(piece.Footprint, slot.Position) < StartClearRadius - Epsilon)
                    {
                        problems.Add($"開始位置 {slot.Name} の旋回の範囲に {piece.Name} がある");
                    }
                }
            }

            return problems;
        }

        /// <summary>両軍の開始位置どうしは一直線に見通せず、中央の直線区間は端から端まで見通せる。</summary>
        public List<string> CheckSightLines()
        {
            var problems = new List<string>();
            foreach (YakimaTankFieldSlot a in Slots.Where(s => s.Team == YakimaTankFieldTeam.A))
            {
                foreach (YakimaTankFieldSlot b in Slots.Where(s => s.Team == YakimaTankFieldTeam.B))
                {
                    if (FirstBlocker(At(a.Position, SightHeight), At(b.Position, SightHeight)) == null)
                    {
                        problems.Add($"開始位置 {a.Name} と {b.Name} が一直線に見通せる");
                    }
                }
            }

            YakimaTankFieldPassage central = Passages.FirstOrDefault(p => p.Name == "CentralStraight");
            if (central == null)
            {
                problems.Add("中央の直線区間（CentralStraight）がない");
            }
            else
            {
                Vector2 south = new Vector2(central.Area.center.x, central.Area.yMin);
                Vector2 north = new Vector2(central.Area.center.x, central.Area.yMax);
                YakimaTankFieldPiece blocker = FirstBlocker(At(south, SightHeight), At(north, SightHeight));
                if (blocker != null)
                {
                    problems.Add($"中央の直線区間を {blocker.Name} がさえぎっている");
                }
            }

            return problems;
        }

        /// <summary>Spawn とパネルは走行域の外の床の上にあり、開始位置と通路の中心からの射線が箱で切れる。</summary>
        public List<string> CheckShelter()
        {
            var problems = new List<string>();
            foreach ((string name, Vector2 position) in ShelterTargets())
            {
                if (DriveArea.Contains(position) || !FloorArea.Contains(position))
                {
                    problems.Add($"{name} が走行域の外の床の上にない");
                    continue;
                }

                foreach ((string sourceName, Vector2 source) in ShelterSources())
                {
                    if (FirstBlocker(At(source, SightHeight), At(position, HeadHeight)) == null)
                    {
                        problems.Add($"{sourceName} から {name} への射線を切る箱がない");
                    }
                }
            }

            return problems;
        }

        /// <summary>射線から守る所（Spawn とパネル）。</summary>
        public IEnumerable<(string Name, Vector2 Position)> ShelterTargets()
        {
            yield return ("Spawn", Spawn);
            yield return ("パネル", Panel);
        }

        /// <summary>射線の出どころとして確かめる所（開始位置と、通路の中心）。</summary>
        public IEnumerable<(string Name, Vector2 Position)> ShelterSources()
        {
            return Slots.Select(s => ("開始位置 " + s.Name, s.Position)).Concat(Passages.Select(p => ("通路 " + p.Name, p.Area.center)));
        }

        /// <summary>歩く道が床の上にあり、壁・パネルに当たらず、出入口は車両の通れない幅。</summary>
        public List<string> CheckWalkPaths()
        {
            var problems = new List<string>();

            // 定数どうしの比較のままだと、コンパイラが分岐を到達しないコードとして警告する（定数を直したときの確かめなので残す）。
            float gate = GateWidth;
            if (gate >= ReferenceVehicleWidth || gate < PedestrianRadius * 2f + 0.5f)
            {
                problems.Add($"出入口の幅 {gate} m が、人だけが通れる幅ではない");
            }

            var panel = new Bounds(At(Panel, 1f), new Vector3(0.2f, 2f, PanelHalfWidth * 2f));
            for (int index = 0; index < WalkPaths.Count; index++)
            {
                Vector2[] path = WalkPaths[index];
                if (path.Any(point => !FloorArea.Contains(point)))
                {
                    problems.Add($"歩く道 {index + 1} が床の外へ出ている");
                }

                for (int i = 0; i + 1 < path.Length; i++)
                {
                    Vector3 from = At(path[i], 1f);
                    Vector3 to = At(path[i + 1], 1f);
                    foreach (YakimaTankFieldPiece piece in Pieces.Where(p => p.Blocks && SegmentHitsBox(from, to, Inflate(p.Bounds, PedestrianRadius))))
                    {
                        problems.Add($"歩く道 {index + 1} の {i + 1} 本目が {piece.Name} に当たる");
                    }

                    if (SegmentHitsBox(from, to, Inflate(panel, PedestrianRadius)))
                    {
                        problems.Add($"歩く道 {index + 1} の {i + 1} 本目がパネルに当たる");
                    }
                }
            }

            return problems;
        }

        /// <summary>坂は勾配の上限以下で、下の端が床（y = 0）に、上の端が盛土の上面に、段なくつながる。</summary>
        public List<string> CheckBerm()
        {
            var problems = new List<string>();
            List<YakimaTankFieldPiece> tops = Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Plateau).ToList();
            foreach (YakimaTankFieldPiece ramp in Pieces.Where(p => p.Kind == YakimaTankFieldPieceKind.Ramp))
            {
                if (Mathf.Abs(ramp.Pitch) > BermSlope + Epsilon)
                {
                    problems.Add($"{ramp.Name} の勾配 {Mathf.Abs(ramp.Pitch):F1} 度が {BermSlope} 度より急");
                }

                ramp.RampEnds(out Vector2 low, out Vector2 high);
                if (Mathf.Abs(low.y) > Epsilon)
                {
                    problems.Add($"{ramp.Name} の下の端が床から {low.y:F3} m ずれている");
                }

                bool joined = tops.Any(top =>
                    Mathf.Abs(high.y - top.Bounds.max.y) <= Epsilon &&
                    (Mathf.Abs(high.x - top.Bounds.min.z) <= Epsilon || Mathf.Abs(high.x - top.Bounds.max.z) <= Epsilon) &&
                    Mathf.Abs(ramp.Footprint.xMin - top.Footprint.xMin) <= Epsilon && Mathf.Abs(ramp.Footprint.xMax - top.Footprint.xMax) <= Epsilon);
                if (!joined)
                {
                    problems.Add($"{ramp.Name} の上の端が盛土の上面に段なくつながっていない");
                }
            }

            return problems;
        }

        /// <summary>南北の鏡像（A と B の入れ替え）に、同じ種類・大きさの箱がある。</summary>
        public List<string> CheckSymmetry()
        {
            var problems = new List<string>();
            foreach (YakimaTankFieldPiece piece in Pieces)
            {
                var mirrored = new Vector3(piece.Center.x, piece.Center.y, -piece.Center.z);
                bool found = Pieces.Any(other => other.Kind == piece.Kind &&
                                                 (other.Center - mirrored).sqrMagnitude <= Epsilon * Epsilon &&
                                                 (other.Size - piece.Size).sqrMagnitude <= Epsilon * Epsilon &&
                                                 Mathf.Abs(other.Pitch + piece.Pitch) <= Epsilon);
                if (!found)
                {
                    problems.Add($"{piece.Name} の南北の鏡像の箱がない");
                }
            }

            return problems;
        }

        /// <summary>線分 from–to に当たる、見通しを切る箱（坂は除く。低く、傾いているので軸平行の判定に合わない）。</summary>
        internal YakimaTankFieldPiece FirstBlocker(Vector3 from, Vector3 to)
        {
            return Pieces.Where(p => p.Kind != YakimaTankFieldPieceKind.Floor && p.Kind != YakimaTankFieldPieceKind.Ramp)
                .FirstOrDefault(p => SegmentHitsBox(from, to, p.Bounds));
        }

        /// <summary>フィールドの平面の点（x が X、y が Z）を、床の上面から height の高さの点にする。</summary>
        internal static Vector3 At(Vector2 position, float height)
        {
            return new Vector3(position.x, height, position.y);
        }

        /// <summary>線分と軸平行の箱が交わるか（スラブ法）。</summary>
        internal static bool SegmentHitsBox(Vector3 from, Vector3 to, Bounds box)
        {
            Vector3 delta = to - from;
            float enter = 0f;
            float exit = 1f;
            for (int axis = 0; axis < 3; axis++)
            {
                if (Mathf.Abs(delta[axis]) < 1e-6f)
                {
                    if (from[axis] < box.min[axis] || from[axis] > box.max[axis])
                    {
                        return false;
                    }

                    continue;
                }

                float a = (box.min[axis] - from[axis]) / delta[axis];
                float b = (box.max[axis] - from[axis]) / delta[axis];
                enter = Mathf.Max(enter, Mathf.Min(a, b));
                exit = Mathf.Min(exit, Mathf.Max(a, b));
                if (enter > exit)
                {
                    return false;
                }
            }

            return true;
        }

        private void CheckConnection(string fromName, string toName, List<string> problems)
        {
            YakimaTankFieldPassage from = Passages.FirstOrDefault(p => p.Name == fromName);
            YakimaTankFieldPassage to = Passages.FirstOrDefault(p => p.Name == toName);
            if (from == null || to == null)
            {
                problems.Add($"通路 {(from == null ? fromName : toName)} がない");
                return;
            }

            float x = Mathf.Min(from.Area.xMax, to.Area.xMax) - Mathf.Max(from.Area.xMin, to.Area.xMin);
            float z = Mathf.Min(from.Area.yMax, to.Area.yMax) - Mathf.Max(from.Area.yMin, to.Area.yMin);
            if (x < -Epsilon || z < -Epsilon || Mathf.Max(x, z) < MinPassageWidth - Epsilon)
            {
                problems.Add($"通路 {fromName} と {toName} が、通路の幅以上の口でつながっていない");
            }
        }

        private void Box(string name, YakimaTankFieldPieceKind kind, float xMin, float xMax, float zMin, float zMax, float yMin, float yMax)
        {
            Pieces.Add(new YakimaTankFieldPiece
            {
                Name = name,
                Kind = kind,
                Center = new Vector3((xMin + xMax) * 0.5f, (yMin + yMax) * 0.5f, (zMin + zMax) * 0.5f),
                Size = new Vector3(xMax - xMin, yMax - yMin, zMax - zMin)
            });
        }

        /// <summary>X が xMin〜xMax、上面が footZ（高さ 0）から crestZ（盛土の高さ）へ上る板。</summary>
        private void Ramp(string name, float xMin, float xMax, float footZ, float crestZ, float height = BermHeight)
        {
            float radians = BermSlope * Mathf.Deg2Rad;
            float pitch = crestZ > footZ ? -BermSlope : BermSlope;
            Quaternion rotation = Quaternion.Euler(pitch, 0f, 0f);
            var top = new Vector3((xMin + xMax) * 0.5f, height * 0.5f, (footZ + crestZ) * 0.5f);
            Pieces.Add(new YakimaTankFieldPiece
            {
                Name = name,
                Kind = YakimaTankFieldPieceKind.Ramp,
                Center = top - rotation * Vector3.up * (RampThickness * 0.5f),
                Size = new Vector3(xMax - xMin, RampThickness, height / Mathf.Sin(radians)),
                Pitch = pitch
            });
        }

        private void Passage(string name, float xMin, float xMax, float zMin, float zMax)
        {
            Passages.Add(new YakimaTankFieldPassage { Name = name, Area = Rect.MinMaxRect(xMin, zMin, xMax, zMax) });
        }

        private static Bounds Inflate(Bounds bounds, float margin)
        {
            bounds.Expand(new Vector3(margin * 2f, 0f, margin * 2f));
            return bounds;
        }

        /// <summary>inner が outer の中にある（辺が重なってもよい）。</summary>
        private static bool Inside(Rect outer, Rect inner)
        {
            return inner.xMin >= outer.xMin - Epsilon && inner.xMax <= outer.xMax + Epsilon &&
                   inner.yMin >= outer.yMin - Epsilon && inner.yMax <= outer.yMax + Epsilon;
        }

        /// <summary>面積のある重なり（辺が触れるだけは数えない）。</summary>
        private static bool Overlaps(Rect a, Rect b)
        {
            return Mathf.Min(a.xMax, b.xMax) - Mathf.Max(a.xMin, b.xMin) > Epsilon &&
                   Mathf.Min(a.yMax, b.yMax) - Mathf.Max(a.yMin, b.yMin) > Epsilon;
        }

        private static float Distance(Rect rect, Vector2 point)
        {
            float dx = Mathf.Max(rect.xMin - point.x, 0f, point.x - rect.xMax);
            float dz = Mathf.Max(rect.yMin - point.y, 0f, point.y - rect.yMax);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
