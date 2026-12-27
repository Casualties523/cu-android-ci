using UnityEngine;

// 挖方块的移植兼容层。
// 原版"砍墙"只有一条路：Body.Attack 里 Physics2D.RaycastAll(手, 朝向, atk.distance)
// 命中带 BlockGround 标签的碰撞体（每个 Chunk 是一个 CompositeCollider2D）才扣伤害。
// 角色贴在/嵌在方块里时，Box2D 从碰撞体内部发出的射线打不到任何东西 -> 这一击一点伤害都不掉；
// 而"站在软方块上被顶掉"走的是另一条纯数据网格的路（Body 里 standingOn.health<=1 那段），
// 所以会出现"有些能挖、有些一点血都不掉"。
// 这里补一条数据网格兜底：一条 BlockGround 都没打中时，沿挥击方向按网格逐步采样，
// 命中第一格实心方块就直接按同一份伤害调 DamageBlock。
public static class CiDig
{
    public static bool FallbackOn = true;
    public static int Hits;
    public static int Misses;
    public static string Last = "-";

    public static void Reset()
    {
        Hits = 0;
        Misses = 0;
        Last = "-";
    }

    public static RaycastHit2D[] RaycastAllOrGrid(Vector2 origin, Vector2 dir, float dist, float dmg, bool metal)
    {
        RaycastHit2D[] hits = Physics2D.RaycastAll(origin, dir, dist);
        try
        {
            if (!FallbackOn) return hits;
            bool hasBlock = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Transform t = hits[i].transform;
                if (t == null) continue;
                if (!t.CompareTag("BlockGround")) continue;
                hasBlock = true;
                break;
            }
            if (hasBlock) return hits;
            WorldGeneration w = WorldGeneration.world;
            if (w == null) return hits;
            float maxD = Mathf.Min(dist, 1.2f);
            Vector2Int lastCell = new Vector2Int(int.MinValue, int.MinValue);
            for (float d = 0.15f; d <= maxD; d += 0.15f)
            {
                Vector2 p = origin + dir * d;
                Vector2Int cell = w.WorldToBlockPos(p);
                if (cell == lastCell) continue;
                lastCell = cell;
                ushort b = w.GetBlock(cell);
                if (b == 0) continue;
                BlockInfo info = w.GetBlockInfo(b);
                if (info == null) continue;
                if (info.health <= 1f) continue;   // 软方块交给原版 standingOn 那条路
                w.DamageBlock(cell, dmg, true, metal);
                WorldGeneration.CreateDamageNumber(p, (int)dmg);
                Hits++;
                Last = "grid " + cell.x + "," + cell.y + " id=" + b
                     + " hp=" + info.health.ToString("0") + " dmg=" + dmg.ToString("0");
                return new RaycastHit2D[0];
            }
            Misses++;
        }
        catch (System.Exception e)
        {
            Last = "err " + e.GetType().Name;
        }
        return hits;
    }
}
