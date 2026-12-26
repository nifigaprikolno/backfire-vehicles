using Sandbox;

/// <summary>Apply the local occupant's field of view after the player camera, before wreck cinematics.</summary>
public sealed class SeatCameraPreferences : Component, ICameraModifier
{
	int ICameraModifier.CameraOrder => 9000;
	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		var seat = GetComponent<CarSeat>();
		if ( !seat.IsValid() || !seat.IsLocallyOccupied || camera != Scene.Camera ) return;
		view.FieldOfView = camera.FovAxis == CameraComponent.Axis.Vertical
			? LocalDrivingPreferences.VerticalFov
			: CameraFov.HorizontalFromVertical( LocalDrivingPreferences.VerticalFov, CameraFov.ScreenAspect );
	}
}
