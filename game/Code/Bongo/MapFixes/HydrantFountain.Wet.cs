using System.Collections.Generic;
using Sandbox;

/// <summary>
/// The wet pavement round a hydrant fountain: engine <see cref="Decal"/>s that darken what they land on (multiply)
/// and make it shiny (low roughness), so the street catches the sky like real wet asphalt.
///
/// The puddle spreads by laying a bigger patch now and then rather than resizing one (a decal is placed once and
/// left alone; resizing every frame is what lagged the tyre marks, DEVELOPING.md): a small dark glossy puddle at the
/// stem first, then wider, lighter wet patches over it, so the middle ends up darkest. They lean a little the way
/// the water is carried. After the water stops they fade over <see cref="DrySeconds"/> (one tint change a second)
/// and go. Full quality: 4 patches (radii 45, 95, 150 and 215 in), low: 2 (70 and 160).
/// </summary>
public sealed partial class HydrantFountain
{
	const float DrySeconds = 35f;
	const float WetDepth = 40f;

	/// <summary>When each patch is laid (seconds of flow), its radius (in), and whether it's the dark puddle.</summary>
	static readonly (float At, float Radius, bool Puddle)[] WetSteps = { (0f, 45f, true), (3f, 95f, false), (9f, 150f, false), (20f, 215f, false) };
	static readonly (float At, float Radius, bool Puddle)[] WetStepsLow = { (0f, 70f, true), (10f, 160f, false) };

	readonly List<Decal> _wet = new();
	GameObject _wetRoot;
	float _wetAge;
	int _wetLaid;
	float _dryAge;
	float _dryStep;
	float _wetRadius;

	bool WetGone => _wet.Count == 0;

	/// <summary>How far the wet ground reaches now (for the ripples).</summary>
	float WetRadius => _wetRadius;

	void UpdateWet( float dt, bool draw, bool low, Look look )
	{
		if ( Stopping )
		{
			if ( _pressure > 0f || _wet.Count == 0 )
				return;

			_dryAge += dt;
			if ( _dryAge >= DrySeconds )
			{
				DestroyWet();
				return;
			}

			// dry off: one tint change a second, not every frame
			if ( _dryAge - _dryStep >= 1f )
			{
				_dryStep = _dryAge;
				var left = 1f - _dryAge / DrySeconds;
				foreach ( var decal in _wet )
				{
					if ( decal.IsValid() )
						decal.ColorTint = Color.White.WithAlpha( left );
				}
			}

			return;
		}

		_wetAge += dt;
		if ( !draw || look.Wet <= 0f )
			return;

		var steps = low ? WetStepsLow : WetSteps;
		if ( _wetLaid >= steps.Length || _wetAge < steps[_wetLaid].At )
			return;

		var step = steps[_wetLaid++];
		var radius = step.Radius * look.Wet;
		var lean = MathF.Tan( look.Lean * MathF.PI / 180f );
		LayWet( Ground + _leanDirection * (radius * 0.25f * MathF.Sign( lean )), radius, step.Puddle );
	}

	void LayWet( Vector3 centre, float radius, bool puddle )
	{
		if ( !_wetRoot.IsValid() )
		{
			_wetRoot = _scene.CreateObject();
			_wetRoot.Name = "Hydrant wet ground";
			MakeLocal( _wetRoot );
			_wetRoot.WorldPosition = Ground;
		}

		var go = new GameObject( _wetRoot, true, puddle ? "puddle" : "wet patch" );
		MakeLocal( go );
		go.WorldPosition = centre + Vector3.Up * (WetDepth * 0.25f);
		go.WorldRotation = Rotation.LookAt( Vector3.Down, Vector3.Forward );

		var decal = go.Components.Create<Decal>();
		decal.Decals = [puddle ? PuddleDecal : WetDecal];
		decal.Depth = WetDepth; // reaches down off the kerb into the gutter
		decal.Transient = true;
		decal.Size = new Vector2( radius * 2f, radius * 2f );
		decal.ColorTint = Color.White;
		// Rotation left at its random spin, so no two patches line up

		_wet.Add( decal );
		_wetRadius = MathF.Max( _wetRadius, radius );
	}

	void DestroyWet()
	{
		if ( _wetRoot.IsValid() )
			_wetRoot.Destroy();

		_wetRoot = null;
		_wet.Clear();
		_wetRadius = 0f;
	}
}
