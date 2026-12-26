using System.IO;
using Sandbox;
using Editor;

/// <summary>
/// Editor counterpart to <see cref="TrafficSystem"/> height tracing: writes updated
/// <see cref="TrafficNetworkResource"/> JSON back to the <c>.trafnet</c> asset on disk
/// and triggers an incremental recompile.
/// </summary>
public static class TrafficNetworkSave
{
	[EditorEvent.Frame]
	public static void Tick()
	{
		var net = TrafficSystem.PendingSave;
		if ( net is null )
			return;

		TrafficSystem.PendingSave = null;

		var relative = net.ResourcePath;
		if ( string.IsNullOrWhiteSpace( relative ) )
			relative = TrafficSystem.DefaultNetworkPath;

		var absolute = Path.Combine( Project.Current.GetAssetsPath(), relative );

		if ( !string.IsNullOrEmpty( TrafficSystem.PendingJson ) )
		{
			var json = TrafficSystem.PendingJson;
			TrafficSystem.PendingJson = null;
			File.WriteAllText( absolute, json, System.Text.Encoding.UTF8 );
			Log.Info( $"[Traffic] Wrote traced network JSON to {absolute}" );
		}

		var asset = AssetSystem.FindByPath( absolute );
		if ( asset is not null )
		{
			asset.Compile( full: false );
			Log.Info( $"[Traffic] Recompiled asset {asset.Path}" );
		}
		else
		{
			Log.Warning( $"[Traffic] Could not find asset at {absolute} to recompile" );
		}
	}
}
