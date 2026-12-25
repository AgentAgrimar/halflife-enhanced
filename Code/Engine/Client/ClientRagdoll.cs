using System;

namespace GoldSrc;

public sealed class ClientRagdoll : Component
{
	public const string Tag = "ragdoll";

	private const float OpaqueAlpha = 255f;
	private const float ImpactStrength = 4000f;
	private const float ExplosionStrength = 500f;
	private const float SleepTolerance = 1f;
	private const double TickInterval = 0.015;

	private readonly Vector3[] _attachments = new Vector3[4];
	private readonly TranslucentMaterials _translucentMaterials = new();
	private readonly List<(int Bone, Transform Local)> _rootBones = [];
	private readonly List<RagdollPinEntry> _pins = [];

	private SkinnedModelRenderer _renderer;
	private ModelPhysics _physics;
	private Studio.File _header;
	private string _modelName;
	private int _body;
	private int _skin;
	private Effects _effects;
	private int _lightMultiplier;
	private (int Top, int Bottom) _colors;
	private float _alpha = OpaqueAlpha;
	private bool _fadingOut;
	private Vector3 _lastOrigin;
	private float _idleTime;
	private float _nextSettleDelay;

	internal BBox Bounds => _renderer.Bounds;

	internal static bool Supports( Sandbox.Model model ) => model?.Physics is { Parts: [{ BoneName.Length: > 0 }, ..] };

	internal bool Asleep => _physics.Bodies[0].Component.Sleeping;

	internal double CreateTime { get; private set; }

	internal bool Player { get; private set; }

	internal Vector3 Origin => _physics.Bodies[0].Component.WorldPosition;

	internal void Init( SkinnedModelRenderer renderer, Studio.File header, string modelName, int body, int skin, Effects effects, int lightMultiplier, Transform[] previous, Transform[] current, float boneTime, Vector3 force, int forceBone, (int Top, int Bottom) colors, bool player )
	{
		Player = player;

		_renderer = renderer;
		_header = header;
		_modelName = modelName;
		_body = body;
		_skin = skin;
		_effects = effects;
		_lightMultiplier = lightMultiplier;
		_colors = colors;

		CreateTime = Client.Current.ClientTime;

		_idleTime = 0f;
		_nextSettleDelay = (float)TickInterval;

		SetupPhysicsAndBones();

		var totalMass = 0f;

		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var physicsBody = _physics.Bodies[i];
			var from = previous[physicsBody.Bone];
			var to = current[physicsBody.Bone];
			var rotation = to.Rotation * from.Rotation.Inverse;
			var axis = new Vector3( rotation.x, rotation.y, rotation.z );
			var angle = 2f * MathF.Atan2( axis.Length, rotation.w );

			if ( angle > MathF.PI )
				angle -= 2f * MathF.PI;

			physicsBody.Component.WorldTransform = to;
			physicsBody.Component.Velocity = (to.Position - from.Position) / boneTime;
			physicsBody.Component.AngularVelocity = axis.Length > 0f ? axis.Normal * (angle / boneTime) : Vector3.Zero;

			totalMass += physicsBody.Component.Mass;
		}

		if ( force == Vector3.Zero )
		{
			_lastOrigin = Origin;
			return;
		}

		var forceBody = FindBody( forceBone ) ?? _physics.Bodies[0].Component;
		var forcePosition = forceBody.WorldPosition;

		totalMass = MathF.Max( totalMass, 1f );

		forceBody.ApplyImpulse( force );

		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var physicsBody = _physics.Bodies[i];

			if ( physicsBody.Component != forceBody )
				physicsBody.Component.ApplyImpulseAt( forcePosition, force * (physicsBody.Component.Mass / totalMass) );
		}

		_lastOrigin = Origin;
	}

	internal void InitFromSave( SkinnedModelRenderer renderer, StudioModel model, in RagdollEntry entry )
	{
		Player = false;

		_renderer = renderer;
		_header = model.File;
		_modelName = entry.ModelName;
		_body = entry.Body;
		_skin = entry.Skin;
		_effects = (Effects)entry.Effects;
		_lightMultiplier = entry.LightMultiplier;
		_colors = (entry.TopColor, entry.BottomColor);
		_alpha = entry.Alpha;
		_fadingOut = entry.FadingOut;

		CreateTime = Client.Current.ClientTime;
		_idleTime = MathF.Max( entry.TimeSinceOriginChange, 0f );
		_nextSettleDelay = (float)TickInterval;

		SetupPhysicsAndBones();

		foreach ( var saved in entry.Bodies )
		{
			var body = FindBodyByBone( saved.Bone );

			if ( body is null )
				continue;

			body.WorldTransform = new Transform( saved.Position, saved.Rotation );
			body.Velocity = saved.Sleeping ? Vector3.Zero : saved.Velocity;
			body.AngularVelocity = saved.Sleeping ? Vector3.Zero : saved.AngularVelocity;
			body.Sleeping = saved.Sleeping;
		}

		_lastOrigin = Origin;

		if ( entry.Pins is null )
			return;

		foreach ( var pin in entry.Pins )
		{
			if ( FindBodyByBone( pin.Bone ) is { } body )
				Pin( body, pin.Position, pin.Anchor );
		}
	}

	internal RagdollEntry? ToSaveEntry()
	{
		if ( string.IsNullOrEmpty( _modelName ) || _physics is null || _physics.Bodies.Count == 0 || _alpha <= 0f )
			return null;

		var bodies = new RagdollBodyEntry[_physics.Bodies.Count];

		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var body = _physics.Bodies[i];
			var transform = body.Component.WorldTransform;

			bodies[i] = new RagdollBodyEntry(
				body.Bone,
				transform.Position,
				transform.Rotation,
				body.Component.Velocity,
				body.Component.AngularVelocity,
				body.Component.Sleeping );
		}

		return new RagdollEntry(
			_modelName,
			_body,
			_skin,
			(byte)_effects,
			_lightMultiplier,
			_colors.Top,
			_colors.Bottom,
			_alpha,
			_fadingOut,
			_idleTime,
			bodies,
			[.. _pins] );
	}

	private void SetupPhysicsAndBones()
	{
		GameObject.Tags.Add( Tag );

		_physics = AddComponent<ModelPhysics>();
		_physics.Model = _renderer.Model;
		_physics.Renderer = _renderer;

		var rootBind = _renderer.Model.GetBoneTransform( _physics.Bodies[0].Bone );

		for ( var bone = 0; bone < _header.Bones.Length; bone++ )
		{
			if ( FindBody( bone ) is null )
				_rootBones.Add( (bone, rootBind.ToLocal( _renderer.Model.GetBoneTransform( bone ) )) );
		}
	}

	private Rigidbody FindBodyByBone( int bone )
	{
		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var body = _physics.Bodies[i];

			if ( body.Bone == bone )
				return body.Component;
		}

		return null;
	}

	private int FindBoneForBody( Rigidbody component )
	{
		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var body = _physics.Bodies[i];

			if ( body.Component == component )
				return body.Bone;
		}

		return -1;
	}

	private Rigidbody FindBody( int bone )
	{
		for ( ; bone >= 0 && bone < _header.Bones.Length; bone = _header.Bones[bone].Parent )
		{
			for ( var i = 0; i < _physics.Bodies.Count; i++ )
			{
				var body = _physics.Bodies[i];

				if ( body.Bone == bone )
					return body.Component;
			}
		}

		return null;
	}

	internal void Impact( Vector3 position, Vector3 direction )
	{
		_physics.Bodies[0].Component.ApplyImpulseAt( position, direction.Normal * ImpactStrength );

		_idleTime = 0f;
		_lastOrigin = Origin;
	}

	internal void Explode( Vector3 blast )
	{
		_physics.Bodies[0].Component.ApplyImpulse( blast * (Player ? ImpactStrength : ExplosionStrength) );

		_idleTime = 0f;
		_lastOrigin = Origin;
	}

	internal void Pin( Rigidbody body, Vector3 position, Vector3 anchor )
	{
		body.MassOverride = body.Mass * 2f;

		var joint = new GameObject( body.GameObject, true, "bolt" ) { WorldPosition = position }.AddComponent<BallJoint>();

		joint.Friction = 0f;
		joint.Body = new GameObject( GameObject, true, "bolt anchor" ) { WorldPosition = anchor };

		var bone = FindBoneForBody( body );

		if ( bone >= 0 )
			_pins.Add( new RagdollPinEntry( bone, position, anchor ) );
	}

	internal void FadeOut() => _fadingOut = true;

	private void CheckSettle()
	{
		var client = Client.Current;

		if ( client?.WorldLoaded != true || Asleep )
			return;

		var dt = Time.Delta;

		if ( dt <= 0f )
			return;

		_nextSettleDelay -= dt;

		if ( _nextSettleDelay > 0f )
			return;

		_nextSettleDelay = (float)TickInterval;

		var origin = Origin;
		var delta = origin - _lastOrigin;

		if ( MathF.Abs( delta.x ) > SleepTolerance || MathF.Abs( delta.y ) > SleepTolerance || MathF.Abs( delta.z ) > SleepTolerance )
		{
			_lastOrigin = origin;
			_idleTime = 0f;
			return;
		}

		_idleTime += (float)TickInterval;

		if ( _idleTime < Client.RagdollSleepAfterTime )
			return;

		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var body = _physics.Bodies[i];

			if ( body.Component.Sleeping )
				continue;

			body.Component.Velocity = Vector3.Zero;
			body.Component.AngularVelocity = Vector3.Zero;
			body.Component.Sleeping = true;
		}
	}

	protected override void OnFixedUpdate()
	{
		var client = Client.Current;
		var gravity = client.Gravity / Scene.PhysicsWorld.Gravity.Length;

		for ( var i = 0; i < _physics.Bodies.Count; i++ )
		{
			var body = _physics.Bodies[i];
			var rigidbody = body.Component;

			rigidbody.GravityScale = gravity;

			if ( rigidbody.Sleeping )
				continue;

			var bounds = rigidbody.PhysicsBody.GetBounds();

			if ( client.WaterSurface( bounds ) is { } level )
				rigidbody.ApplyBuoyancy( new Plane( bounds.Center.WithZ( level ), Vector3.Up ), Time.Delta );
		}
	}

	protected override void OnUpdate()
	{
		CheckSettle();

		if ( !_fadingOut )
			return;

		_alpha = (int)MathF.Max( _alpha - ((int)Client.RagdollFadeSpeed * Time.Delta), 0f );

		if ( _alpha == 0f )
			GameObject.Destroy();
	}

	protected override void OnPreRender()
	{
		var client = Client.Current;

		_renderer.Enabled = client?.WorldLoaded == true;

		if ( !_renderer.Enabled )
			return;

		var origin = Origin;
		var light = client.StudioDynamicLight( _effects, RenderFx.None, _lightMultiplier, origin, _header.Header.Flags );
		var attributes = _renderer.Attributes;

		attributes.SetCombo( "D_RENDER_MODE", (int)(_fadingOut ? RenderMode.TransTexture : RenderMode.Normal) );
		attributes.Set( "Blend", _alpha / OpaqueAlpha );
		_translucentMaterials.Apply( _renderer, _fadingOut ? RenderMode.TransTexture : RenderMode.Normal, _header, _colors );
		light.Apply( attributes );

		Array.Fill( _attachments, origin );

		client.StudioEntityLight( 0, origin, _attachments, attributes );

		if ( _renderer.SceneModel is not { } sceneModel )
			return;

		sceneModel.Flags.IsTranslucent = _fadingOut;
		sceneModel.Flags.IsOpaque = !_fadingOut;
		sceneModel.Flags.WantsPrePass = !_fadingOut;

		if ( _rootBones.Count == 0 )
			return;

		var root = WorldTransform.ToLocal( _physics.Bodies[0].Component.WorldTransform );

		foreach ( var (bone, local) in _rootBones )
			sceneModel.SetBoneOverride( bone, root.ToWorld( local ) );
	}
}
