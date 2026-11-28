using Godot;
using System.Collections.Generic;
using SkyBattle3D.Flight;
using SkyBattle3D.Settings;

namespace SkyBattle3D.Mobile;

/// <summary>Desktop Nexus artwork and aircraft presentation, with master hangar meshes and a small mobile light budget.</summary>
public partial class MobileHangarShowcase : Node3D
{
    private Node3D _turntable = null!;
    private AircraftVisuals _visuals = null!;
    private Camera3D _camera = null!;
    private float _clock, _orbit;
    private Rect2 _hero;
    private readonly List<Vector3> _corners = new();
    public AircraftVisuals Visuals => _visuals;

    public override void _Ready()
    {
        Name = "MobileHangarShowcase";
        GetViewport().Scaling3DScale = 0.8f;
        var sky = new ProceduralSkyMaterial
        {
            SkyTopColor=new Color(0.46f,0.50f,0.57f), SkyHorizonColor=new Color(0.36f,0.39f,0.46f),
            GroundHorizonColor=new Color(0.14f,0.24f,0.34f), GroundBottomColor=new Color(0.06f,0.10f,0.16f)
        };
        AddChild(new WorldEnvironment { Environment = new Godot.Environment
        {
            BackgroundMode=Godot.Environment.BGMode.Color, BackgroundColor=new Color("07111F"),
            Sky=new Sky { SkyMaterial=sky }, AmbientLightSource=Godot.Environment.AmbientSource.Sky,
            AmbientLightEnergy=1.45f, AmbientLightSkyContribution=0.62f,
            ReflectedLightSource=Godot.Environment.ReflectionSource.Sky,
            TonemapMode=Godot.Environment.ToneMapper.Aces, TonemapWhite=5.5f
        }});
        AddChild(new DirectionalLight3D { RotationDegrees=new Vector3(-48,-28,0),
            LightColor=new Color(0.89f,0.94f,1), LightEnergy=1.25f, ShadowEnabled=false });
        var key=new SpotLight3D { Position=new Vector3(1.8f,8.2f,6.6f), LightColor=new Color(1,0.96f,0.9f),
            LightEnergy=9, SpotRange=26, SpotAngle=52, SpotAttenuation=0.42f, ShadowEnabled=false };
        AddChild(key); key.LookAt(Vector3.Zero);
        _turntable=new Node3D { RotationDegrees=new Vector3(0,-142,0) }; AddChild(_turntable);
        _visuals=GD.Load<PackedScene>("res://scenes/aircraft/FalconXVisual.tscn").Instantiate<AircraftVisuals>();
        _visuals.UseHangarMaterials=true;
        _visuals.PreferFlightModel=false;
        _turntable.AddChild(_visuals);
        _camera=new Camera3D { Current=true, Fov=41, Near=0.05f, Far=5000 };
        AddChild(_camera);
        var deck=GD.Load<Texture2D>("res://assets/ui/nexus-orbital-deck.png");
        var material=new ShaderMaterial { Shader=GD.Load<Shader>("res://shaders/NexusBackdrop.gdshader") };
        material.SetShaderParameter("orbital_deck",deck);
        material.SetShaderParameter("flip_vertical",true);
        material.SetShaderParameter("artwork_aspect",deck.GetWidth()/(float)deck.GetHeight());
        _camera.AddChild(new MeshInstance3D { Name="NexusOrbitalDeck", Position=new Vector3(0,0,-28),
            Mesh=new QuadMesh { Size=new Vector2(2,2) }, MaterialOverride=material,
            CastShadow=GeometryInstance3D.ShadowCastingSetting.Off, ExtraCullMargin=64 });
        LimitEffects(_visuals);
        CacheCorners();
    }
    public void Select(AircraftClassId id)
    {
        if (_visuals.CurrentClassId != id) _visuals.SetAircraftClass(id);
        _orbit=0;
        CacheCorners();
        LimitEffects(_visuals);
        Frame();

    }
    private void CacheCorners()
    {
        _corners.Clear();
        Collect(_visuals.GetActiveMeshRoot()!);
    }
    private void Collect(Node node)
    {
        if (node is ApexAircraftEffects) return;
        if (node is MeshInstance3D mesh && mesh.Mesh != null)
            for(int i=0;i<8;i++) _corners.Add(_visuals.ToLocal(mesh.ToGlobal(mesh.Mesh.GetAabb().GetEndpoint(i))));
        foreach(Node child in node.GetChildren()) Collect(child);
    }
    private static void LimitEffects(Node node)
    {
        if (node is GpuParticles3D particles) { particles.Emitting=false; particles.Visible=false; }
        if (node is Light3D light) { light.ShadowEnabled=false; light.Visible=false; }
        foreach (Node child in node.GetChildren()) LimitEffects(child);
    }
    public void SetHeroArea(Rect2 area)
    {
        if (_hero==area) return;
        _hero=area;
        Frame();
    }
    public void Orbit(float normalizedTravel) { _orbit += normalizedTravel*180; }
    public override void _Process(double delta)
    {
        float dt=(float)delta;
        _clock+=dt;
        float sway=UserSettings.ReduceCameraEffects?0:Mathf.Sin(_clock*0.45f)*1.4f;
        float yaw=_visuals.CurrentClassId==AircraftClassId.KittyNeon?142:
            _visuals.CurrentClassId==AircraftClassId.Titanclaw?-132:-142;
        _turntable.RotationDegrees=new Vector3(0,yaw+_orbit+sway,0);
        _visuals.UpdateVisualState(0.26f,false,0,0,dt);
        Frame();
    }
    private void Frame()
    {
        if (_camera==null || _visuals==null || _hero.Size.X<=0) return;
        Aabb bounds=_visuals.LocalVisualBounds;
        if(!bounds.HasVolume()) return;
        Vector2 viewport=GetViewport().GetVisibleRect().Size;
        float aspect=viewport.X/Mathf.Max(viewport.Y,1), tan=Mathf.Tan(Mathf.DegToRad(41*0.5f));
        float width=_hero.Size.X/viewport.X*0.88f, height=_hero.Size.Y/viewport.Y*0.88f;
        Basis basis=Basis.LookingAt(new Vector3(0,-0.30f,-1),Vector3.Up);
        Transform3D transform=_visuals.GlobalTransform;
        Vector3 center=transform*bounds.GetCenter();
        Basis inverse=basis.Inverse();
        // Center the actual projected mesh, instead of the empty corners of its aggregate 3D box.
        Vector3 low=new(float.PositiveInfinity,float.PositiveInfinity,float.PositiveInfinity);
        Vector3 high=new(float.NegativeInfinity,float.NegativeInfinity,float.NegativeInfinity);
        foreach(Vector3 corner in _corners)
        {
            Vector3 p=inverse*(transform*corner-center);
            low=low.Min(p); high=high.Max(p);
        }
        center+=basis*new Vector3((low.X+high.X)/2,(low.Y+high.Y)/2,0);
        float distance=1;
        foreach(Vector3 corner in _corners)
        {
            Vector3 point=inverse*(transform*corner-center);
            distance=Mathf.Max(distance,point.Z+Mathf.Max(Mathf.Abs(point.X)/(width*aspect*tan),Mathf.Abs(point.Y)/(height*tan)));
        }
        Vector2 offset=(_hero.GetCenter()/viewport-Vector2.One*0.5f)*2;
        _camera.GlobalBasis=basis;
        _camera.GlobalPosition=center+basis*new Vector3(-offset.X*distance*aspect*tan,offset.Y*distance*tan,distance);
    }
}
