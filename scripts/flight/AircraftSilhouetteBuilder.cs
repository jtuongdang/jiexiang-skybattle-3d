using Godot;

namespace SkyBattle3D.Flight;

/// <summary>
/// Builds high-readability temporary 3D meshes for Viper R, Titan G, and Phantom V
/// with radically distinct silhouettes when viewed from chase camera (rear) and at combat distances (150-600m):
/// - Viper R: Needle-nose Forward-Swept Wing + Front Canards + Inward-Canted V-Tails
/// - Titan G: Broad Twin-Boom Armored Gunship + Under-Wing Cannon Pods + High H-Tail Bridge
/// - Phantom V: Tailless Cranked-Diamond Stealth Flying Wing (Zero Vertical Stabilizers)
/// Naming convention preserves "Accent", "CanopyGlass", "WingLight", "EngineCore" so team tinting & Hangar materials work seamlessly.
/// </summary>
public static class AircraftSilhouetteBuilder
{
    public static Node3D BuildCustomModelRoot(AircraftClassId classId, bool inHangar)
    {
        Node3D root = new() { Name = $"ProceduralModel_{classId}" };

        switch (classId)
        {
            case AircraftClassId.ViperR:
                PopulateViperR(root, inHangar);
                break;
            case AircraftClassId.TitanG:
                PopulateTitanG(root, inHangar);
                break;
            case AircraftClassId.PhantomV:
                PopulatePhantomV(root, inHangar);
                break;
        }

        return root;
    }

    // =========================================================================
    // 1. VIPER R — FORWARD-SWEPT INTERCEPTOR + FRONT CANARDS + INWARD V-TAILS
    // =========================================================================
    private static void PopulateViperR(Node3D root, bool inHangar)
    {
        StandardMaterial3D hull = CreateHullMat(new Color(0.18f, 0.14f, 0.17f), inHangar);
        StandardMaterial3D dark = CreateHullMat(new Color(0.11f, 0.11f, 0.14f), inHangar);
        StandardMaterial3D accent = CreateAccentMat(new Color(1.0f, 0.18f, 0.24f), new Color(0.95f, 0.14f, 0.20f));
        StandardMaterial3D canopy = CreateCanopyMat(inHangar);
        StandardMaterial3D wingLight = CreateLightMat(new Color(1.0f, 0.35f, 0.20f));
        StandardMaterial3D core = CreateEngineCoreMat();

        // Sleek needle fuselage (-Z nose to +Z tail, ~8.5m long)
        AddPrismOrBox(root, "FuselageCore", new Vector3(1.18f, 0.78f, 5.8f), new Vector3(0, 0.08f, 0.3f), Vector3.Zero, hull);
        AddCone(root, "NeedleNoseCone", 0.04f, 0.56f, 2.65f, new Vector3(0, 0.04f, -3.85f), new Vector3(-90, 0, 0), hull);
        AddBox(root, "SpineAccentStripe", new Vector3(0.26f, 0.14f, 4.8f), new Vector3(0, 0.50f, 0.2f), Vector3.Zero, accent);
        AddBox(root, "CanopyGlass", new Vector3(0.76f, 0.52f, 2.25f), new Vector3(0, 0.48f, -1.35f), new Vector3(6, 0, 0), canopy);

        // Side intakes
        AddBox(root, "IntakeL", new Vector3(0.52f, 0.56f, 3.4f), new Vector3(-0.78f, 0.02f, 0.55f), new Vector3(0, 4, 0), dark);
        AddBox(root, "IntakeR", new Vector3(0.52f, 0.56f, 3.4f), new Vector3(0.78f, 0.02f, 0.55f), new Vector3(0, -4, 0), dark);

        // Signature Forward-Swept Main Wings (swept FORWARD toward -Z!)
        AddBox(root, "ForwardWingL", new Vector3(3.55f, 0.13f, 1.55f), new Vector3(-2.35f, 0.06f, 0.45f), new Vector3(0, 22, 2), hull);
        AddBox(root, "ForwardWingR", new Vector3(3.55f, 0.13f, 1.55f), new Vector3(2.35f, 0.06f, 0.45f), new Vector3(0, -22, -2), hull);
        AddBox(root, "WingAccentL", new Vector3(3.45f, 0.15f, 0.28f), new Vector3(-2.40f, 0.07f, -0.15f), new Vector3(0, 22, 2), accent);
        AddBox(root, "WingAccentR", new Vector3(3.45f, 0.15f, 0.28f), new Vector3(2.40f, 0.07f, -0.15f), new Vector3(0, -22, -2), accent);

        // Wingtip lance missiles/rails + WingLights
        AddBox(root, "WingtipLanceL", new Vector3(0.14f, 0.18f, 2.1f), new Vector3(-4.05f, 0.12f, -0.25f), Vector3.Zero, accent);
        AddBox(root, "WingtipLanceR", new Vector3(0.14f, 0.18f, 2.1f), new Vector3(4.05f, 0.12f, -0.25f), Vector3.Zero, accent);
        AddBox(root, "WingLightL", new Vector3(0.16f, 0.12f, 0.55f), new Vector3(-4.10f, 0.12f, -1.05f), Vector3.Zero, wingLight);
        AddBox(root, "WingLightR", new Vector3(0.16f, 0.12f, 0.55f), new Vector3(4.10f, 0.12f, -1.05f), Vector3.Zero, wingLight);

        // Signature Front Canards near cockpit
        AddBox(root, "CanardL", new Vector3(1.55f, 0.09f, 0.72f), new Vector3(-1.18f, 0.16f, -1.85f), new Vector3(0, -18, 4), accent);
        AddBox(root, "CanardR", new Vector3(1.55f, 0.09f, 0.72f), new Vector3(1.18f, 0.16f, -1.85f), new Vector3(0, 18, -4), accent);

        // Signature Inward-Canted V-Tails (distinct from Falcon X's outward V-tails!)
        AddBox(root, "InwardTailL", new Vector3(0.13f, 1.65f, 1.45f), new Vector3(-0.88f, 0.82f, 2.65f), new Vector3(-14, 0, -24), hull);
        AddBox(root, "InwardTailR", new Vector3(0.13f, 1.65f, 1.45f), new Vector3(0.88f, 0.82f, 2.65f), new Vector3(-14, 0, 24), hull);
        AddBox(root, "TailAccentL", new Vector3(0.15f, 1.45f, 0.28f), new Vector3(-0.88f, 0.82f, 3.15f), new Vector3(-14, 0, -24), accent);
        AddBox(root, "TailAccentR", new Vector3(0.15f, 1.45f, 0.28f), new Vector3(0.88f, 0.82f, 3.15f), new Vector3(-14, 0, 24), accent);

        // Twin elongated thruster shrouds
        AddCone(root, "NozzleL", 0.36f, 0.44f, 0.95f, new Vector3(-0.88f, -0.04f, 3.35f), new Vector3(90, 0, 0), dark);
        AddCone(root, "NozzleR", 0.36f, 0.44f, 0.95f, new Vector3(0.88f, -0.04f, 3.35f), new Vector3(90, 0, 0), dark);
        AddCone(root, "EngineCoreL", 0.26f, 0.28f, 0.22f, new Vector3(-0.88f, -0.04f, 3.55f), new Vector3(90, 0, 0), core);
        AddCone(root, "EngineCoreR", 0.26f, 0.28f, 0.22f, new Vector3(0.88f, -0.04f, 3.55f), new Vector3(90, 0, 0), core);
    }

    // =========================================================================
    // 2. TITAN G — HEAVY ARMORED TWIN-BOOM GUNSHIP + H-TAIL BRIDGE + CANNON PODS
    // =========================================================================
    private static void PopulateTitanG(Node3D root, bool inHangar)
    {
        StandardMaterial3D hull = CreateHullMat(new Color(0.22f, 0.25f, 0.21f), inHangar);
        StandardMaterial3D armor = CreateHullMat(new Color(0.15f, 0.17f, 0.16f), inHangar);
        StandardMaterial3D accent = CreateAccentMat(new Color(0.98f, 0.68f, 0.14f), new Color(0.92f, 0.56f, 0.08f));
        StandardMaterial3D canopy = CreateCanopyMat(inHangar);
        StandardMaterial3D wingLight = CreateLightMat(new Color(1.0f, 0.78f, 0.22f));
        StandardMaterial3D core = CreateEngineCoreMat();

        // Bulky armored central nacelle & blunt nose
        AddBox(root, "ArmoredFuselage", new Vector3(1.95f, 1.12f, 5.4f), new Vector3(0, 0.15f, -0.35f), Vector3.Zero, hull);
        AddBox(root, "NoseArmorNose", new Vector3(1.45f, 0.78f, 2.1f), new Vector3(0, 0.02f, -3.35f), new Vector3(8, 0, 0), armor);
        AddBox(root, "ArmoredCanopyGlass", new Vector3(1.12f, 0.58f, 1.95f), new Vector3(0, 0.76f, -1.55f), new Vector3(5, 0, 0), canopy);
        AddBox(root, "DorsalArmorAccent", new Vector3(0.85f, 0.18f, 3.8f), new Vector3(0, 0.76f, 0.45f), Vector3.Zero, accent);

        // Broad high-mounted straight/slight-taper assault wings (9.2m wingspan!)
        AddBox(root, "HeavyWingL", new Vector3(4.15f, 0.26f, 2.35f), new Vector3(-2.55f, 0.34f, -0.15f), new Vector3(0, -5, -3), hull);
        AddBox(root, "HeavyWingR", new Vector3(4.15f, 0.26f, 2.35f), new Vector3(2.55f, 0.34f, -0.15f), new Vector3(0, 5, 3), hull);
        AddBox(root, "WingChevronAccentL", new Vector3(3.8f, 0.29f, 0.38f), new Vector3(-2.55f, 0.35f, -1.05f), new Vector3(0, -5, -3), accent);
        AddBox(root, "WingChevronAccentR", new Vector3(3.8f, 0.29f, 0.38f), new Vector3(2.55f, 0.35f, -1.05f), new Vector3(0, 5, 3), accent);

        // Signature Under-Wing Heavy Rotary Cannon Pods (protruding forward!)
        AddCone(root, "CannonPodBodyL", 0.38f, 0.42f, 3.2f, new Vector3(-2.35f, -0.22f, -0.65f), new Vector3(90, 0, 0), armor);
        AddCone(root, "CannonPodBodyR", 0.38f, 0.42f, 3.2f, new Vector3(2.35f, -0.22f, -0.65f), new Vector3(90, 0, 0), armor);
        AddCone(root, "CannonBarrelL", 0.14f, 0.16f, 1.4f, new Vector3(-2.35f, -0.22f, -2.55f), new Vector3(90, 0, 0), accent);
        AddCone(root, "CannonBarrelR", 0.14f, 0.16f, 1.4f, new Vector3(2.35f, -0.22f, -2.55f), new Vector3(90, 0, 0), accent);

        // Signature Twin Tail Booms + High Horizontal H-Tail Bridge (unmistakable from rear!)
        AddBox(root, "TailBoomL", new Vector3(0.62f, 0.68f, 4.2f), new Vector3(-1.55f, 0.22f, 1.95f), Vector3.Zero, armor);
        AddBox(root, "TailBoomR", new Vector3(0.62f, 0.68f, 4.2f), new Vector3(1.55f, 0.22f, 1.95f), Vector3.Zero, armor);
        AddBox(root, "VerticalFinL", new Vector3(0.22f, 1.85f, 1.45f), new Vector3(-1.55f, 1.15f, 3.25f), Vector3.Zero, hull);
        AddBox(root, "VerticalFinR", new Vector3(0.22f, 1.85f, 1.45f), new Vector3(1.55f, 1.15f, 3.25f), Vector3.Zero, hull);
        AddBox(root, "HighHTailBridge", new Vector3(3.45f, 0.20f, 1.15f), new Vector3(0.0f, 1.96f, 3.30f), Vector3.Zero, accent);

        AddBox(root, "WingLightL", new Vector3(0.22f, 0.22f, 0.75f), new Vector3(-4.58f, 0.24f, -0.15f), Vector3.Zero, wingLight);
        AddBox(root, "WingLightR", new Vector3(0.22f, 0.22f, 0.75f), new Vector3(4.58f, 0.24f, -0.15f), Vector3.Zero, wingLight);

        // Heavy rectangular twin exhaust housings aligned near (+/-0.94, -0.04, 3.45)
        AddBox(root, "HeavyExhaustShroudL", new Vector3(0.88f, 0.72f, 1.35f), new Vector3(-0.92f, 0.02f, 3.05f), Vector3.Zero, armor);
        AddBox(root, "HeavyExhaustShroudR", new Vector3(0.88f, 0.72f, 1.35f), new Vector3(0.92f, 0.02f, 3.05f), Vector3.Zero, armor);
        AddBox(root, "EngineCoreL", new Vector3(0.62f, 0.46f, 0.18f), new Vector3(-0.92f, 0.0f, 3.60f), Vector3.Zero, core);
        AddBox(root, "EngineCoreR", new Vector3(0.62f, 0.46f, 0.18f), new Vector3(0.92f, 0.0f, 3.60f), Vector3.Zero, core);
    }

    // =========================================================================
    // 3. PHANTOM V — TAILLESS W-DIAMOND STEALTH FLYING WING (ZERO VERTICAL FINS!)
    // =========================================================================
    private static void PopulatePhantomV(Node3D root, bool inHangar)
    {
        StandardMaterial3D hull = CreateHullMat(new Color(0.13f, 0.11f, 0.21f), inHangar);
        StandardMaterial3D edge = CreateHullMat(new Color(0.09f, 0.08f, 0.15f), inHangar);
        StandardMaterial3D accent = CreateAccentMat(new Color(0.68f, 0.28f, 1.0f), new Color(0.58f, 0.22f, 1.0f));
        StandardMaterial3D canopy = CreateCanopyMat(inHangar);
        StandardMaterial3D wingLight = CreateLightMat(new Color(0.45f, 0.88f, 1.0f));
        StandardMaterial3D core = CreateEngineCoreMat();

        // Flat faceted stealth blended-body diamond center (NO vertical tail fins at all!)
        AddBox(root, "StealthCenterBody", new Vector3(2.35f, 0.48f, 5.85f), new Vector3(0, 0.06f, -0.25f), new Vector3(0, 0, 0), hull);
        AddCone(root, "ChiseledStealthBeak", 0.03f, 0.85f, 2.4f, new Vector3(0, 0.04f, -3.75f), new Vector3(-90, 0, 0), edge);
        AddBox(root, "CanopyGlass", new Vector3(0.88f, 0.36f, 2.05f), new Vector3(0, 0.34f, -1.45f), new Vector3(4, 0, 0), canopy);

        // Wide swept stealth flying-wing panels forming a sharp W-trailing-edge diamond (8.9m span, ultra-low profile)
        AddBox(root, "FlyingWingInnerL", new Vector3(3.15f, 0.16f, 2.85f), new Vector3(-2.05f, 0.05f, 0.15f), new Vector3(0, -34, 0), hull);
        AddBox(root, "FlyingWingInnerR", new Vector3(3.15f, 0.16f, 2.85f), new Vector3(2.05f, 0.05f, 0.15f), new Vector3(0, 34, 0), hull);
        AddBox(root, "FlyingWingOuterL", new Vector3(2.35f, 0.10f, 1.35f), new Vector3(-3.55f, 0.08f, 1.35f), new Vector3(0, -42, 6), edge);
        AddBox(root, "FlyingWingOuterR", new Vector3(2.35f, 0.10f, 1.35f), new Vector3(3.55f, 0.08f, 1.35f), new Vector3(0, 42, -6), edge);

        // Glowing neon-violet stealth conduit lines along leading & W-trailing edges
        AddBox(root, "StealthAccentLeadL", new Vector3(4.15f, 0.13f, 0.20f), new Vector3(-2.35f, 0.09f, -0.95f), new Vector3(0, -36, 0), accent);
        AddBox(root, "StealthAccentLeadR", new Vector3(4.15f, 0.13f, 0.20f), new Vector3(2.35f, 0.09f, -0.95f), new Vector3(0, 36, 0), accent);
        AddBox(root, "StealthChevronSpineL", new Vector3(1.45f, 0.14f, 0.18f), new Vector3(-0.65f, 0.31f, 1.45f), new Vector3(0, 28, 0), accent);
        AddBox(root, "StealthChevronSpineR", new Vector3(1.45f, 0.14f, 0.18f), new Vector3(0.65f, 0.31f, 1.45f), new Vector3(0, -28, 0), accent);

        // Subtle low-profile split-rudder wingtip winglets (tiny 0.35m height vs 1.8m tails) + cyan lights
        AddBox(root, "WingLightL", new Vector3(0.14f, 0.14f, 0.75f), new Vector3(-4.35f, 0.16f, 1.85f), Vector3.Zero, wingLight);
        AddBox(root, "WingLightR", new Vector3(0.14f, 0.14f, 0.75f), new Vector3(4.35f, 0.16f, 1.85f), Vector3.Zero, wingLight);

        // Flat B-2 / YF-23 style recessed slit nozzles
        AddBox(root, "StealthSlitDeckL", new Vector3(0.95f, 0.28f, 1.15f), new Vector3(-0.92f, -0.02f, 3.05f), Vector3.Zero, edge);
        AddBox(root, "StealthSlitDeckR", new Vector3(0.95f, 0.28f, 1.15f), new Vector3(0.92f, -0.02f, 3.05f), Vector3.Zero, edge);
        AddBox(root, "EngineCoreL", new Vector3(0.74f, 0.16f, 0.16f), new Vector3(-0.92f, -0.02f, 3.56f), Vector3.Zero, core);
        AddBox(root, "EngineCoreR", new Vector3(0.74f, 0.16f, 0.16f), new Vector3(0.92f, -0.02f, 3.56f), Vector3.Zero, core);
    }

    private static StandardMaterial3D CreateHullMat(Color baseCol, bool inHangar)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = inHangar ? baseCol.Lightened(0.12f) : baseCol,
            Metallic = inHangar ? 0.58f : 0.70f,
            Roughness = inHangar ? 0.30f : 0.36f
        };
    }

    private static StandardMaterial3D CreateAccentMat(Color albedo, Color emission)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = albedo,
            Metallic = 0.28f,
            Roughness = 0.32f,
            EmissionEnabled = true,
            Emission = emission,
            EmissionEnergyMultiplier = 0.75f
        };
    }

    private static StandardMaterial3D CreateCanopyMat(bool inHangar)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = inHangar ? new Color(0.12f, 0.24f, 0.35f) : new Color(0.06f, 0.14f, 0.23f),
            Metallic = 0.80f,
            Roughness = inHangar ? 0.16f : 0.10f
        };
    }

    private static StandardMaterial3D CreateLightMat(Color col)
    {
        return new StandardMaterial3D
        {
            AlbedoColor = col,
            EmissionEnabled = true,
            Emission = col,
            EmissionEnergyMultiplier = 2.6f
        };
    }

    private static StandardMaterial3D CreateEngineCoreMat()
    {
        return new StandardMaterial3D
        {
            AlbedoColor = new Color(1.0f, 0.78f, 0.34f),
            EmissionEnabled = true,
            Emission = new Color(1.0f, 0.52f, 0.12f),
            EmissionEnergyMultiplier = 3.8f
        };
    }

    private static void AddBox(Node3D parent, string name, Vector3 size, Vector3 pos, Vector3 rotDeg, Material mat)
    {
        MeshInstance3D mi = new()
        {
            Name = name,
            Position = pos,
            RotationDegrees = rotDeg,
            Mesh = new BoxMesh { Size = size, Material = mat }
        };
        parent.AddChild(mi);
    }

    private static void AddPrismOrBox(Node3D parent, string name, Vector3 size, Vector3 pos, Vector3 rotDeg, Material mat) =>
        AddBox(parent, name, size, pos, rotDeg, mat);

    private static void AddCone(Node3D parent, string name, float topR, float botR, float height, Vector3 pos, Vector3 rotDeg, Material mat)
    {
        MeshInstance3D mi = new()
        {
            Name = name,
            Position = pos,
            RotationDegrees = rotDeg,
            Mesh = new CylinderMesh
            {
                TopRadius = topR,
                BottomRadius = botR,
                Height = height,
                RadialSegments = 16,
                Material = mat
            }
        };
        parent.AddChild(mi);
    }
}
