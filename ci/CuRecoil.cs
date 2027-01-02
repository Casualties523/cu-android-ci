using UnityEngine;

// CiFix：后坐力补偿（设置页「游戏」分页开关，默认关）
//
// 口径：挖矿 / 砍击 / 开枪这些把角色往后顶的力，**只补水平分量**，竖直分量一律不管。
// 不是“无后坐力”——先照原样吃这一下，再按体力把水平速度补回去；
// 体力不够就只补一部分，绝不会凭空空掉后坐力。
public static class CuRecoil
{
	public static bool On;

	// 每 1 单位水平速度增量要吃掉多少体力（stamina 0~100）。
	// 0.08 大概等于：一记普通挥击 / 一次步枪射击耗掉 0.5~1.5 点体力。
	private const float StaminaPerUnit = 0.08f;

	// dvx：这一下后坐力**实际**加进玩家身上的水平速度增量（正 = 向右）
	// 返回：要加回去的水平速度增量（与 dvx 反号，已按剩余体力打折）
	public static float Compensate(Body body, float dvx)
	{
		if (!On || body == null)
		{
			return 0f;
		}
		float mag = Mathf.Abs(dvx);
		if (mag < 0.0001f)
		{
			return 0f;
		}
		float cost = mag * StaminaPerUnit;
		float ratio = 1f;
		if (body.stamina < cost)
		{
			ratio = Mathf.Clamp01(body.stamina / cost);
		}
		body.stamina = Mathf.Max(0f, body.stamina - cost * ratio);
		return 0f - dvx * ratio;
	}
}
