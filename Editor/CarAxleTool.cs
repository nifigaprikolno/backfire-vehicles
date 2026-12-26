using System;
using Sandbox;
using Editor;

/// <summary>
/// Draggable position handles at each wheel mount point, active whenever a <see cref="Car"/> is
/// selected in the editor. Dragging a handle decomposes the new local position back into
/// <see cref="CarAxle.PositionForward"/>/<see cref="CarAxle.TrackWidth"/>/<see cref="CarAxle.MountHeight"/>
/// - front/back and up/down move just that wheel's axle value, left/right updates the whole
/// axle's (shared, symmetric) track width since both wheels move together either way.
/// </summary>
public class CarAxleTool : EditorTool<Car>
{
	IDisposable undoScope;

	public override void OnUpdate()
	{
		var car = GetSelectedComponent<Car>();

		if ( car is null )
			return;

		using ( Gizmo.Scope( "Car Axle Editor", car.WorldTransform ) )
		{
			EditWheelMount( car, car.FrontAxle, -1f, "front-left-mount" );
			EditWheelMount( car, car.FrontAxle, 1f, "front-right-mount" );
			EditWheelMount( car, car.RearAxle, -1f, "rear-left-mount" );
			EditWheelMount( car, car.RearAxle, 1f, "rear-right-mount" );

			if ( Gizmo.WasLeftMouseReleased )
			{
				undoScope?.Dispose();
				undoScope = null;
			}
		}
	}

	void EditWheelMount( Car car, CarAxle axle, float side, string controlName )
	{
		var local = Vector3.Forward * axle.PositionForward
			+ Vector3.Right * side * axle.TrackWidth * 0.5f
			+ Vector3.Up * axle.MountHeight;

		Gizmo.Draw.Color = Gizmo.Colors.Blue;

		if ( Gizmo.Control.Position( controlName, local, out var newLocal ) )
		{
			undoScope ??= SceneEditorSession.Active.UndoScope( "Edit Car Axle" )
				.WithComponentChanges( car )
				.Push();

			axle.PositionForward = newLocal.x;
			axle.TrackWidth = MathF.Abs( newLocal.y ) * 2f;
			axle.MountHeight = newLocal.z;
		}
	}
}
