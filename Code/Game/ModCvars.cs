namespace HalfLife;

public static class ModCvars
{
	[ConVar( "sv_busters" )]
	private static float SvBusters { get; set; } = 0f;

	[ConVar( "mp_gamemode", ConVarFlags.Replicated )]
	private static string MpGamemode { get; set => GoldSrc.Server.SetServerCvar( "mp_gamemode", ref field, value ); } = "";

	[ConVar( "sv_ragdolls", ConVarFlags.Saved | ConVarFlags.Replicated )]
	public static float Ragdolls { get; set => GoldSrc.Server.SetServerCvar( "sv_ragdolls", ref field, value ); } = 1f;

	[ConVar( "sk_auto_reload_time", ConVarFlags.Replicated )]
	public static float SkAutoReloadTime { get; set => GoldSrc.Server.SetServerCvar( "sk_auto_reload_time", ref field, value ); } = 3f;
}
