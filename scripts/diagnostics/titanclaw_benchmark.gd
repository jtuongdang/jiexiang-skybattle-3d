extends SceneTree

func _initialize() -> void:
	call_deferred("run")

func run() -> void:
	var use_game := OS.get_cmdline_user_args().has("--isolated-game")
	var stage := Node3D.new()
	root.add_child(stage)
	var sky := WorldEnvironment.new()
	var env := Environment.new()
	env.background_mode = Environment.BG_COLOR
	env.background_color = Color("#171E2A")
	env.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	env.ambient_light_color = Color.WHITE
	env.ambient_light_energy = 0.8
	sky.environment = env
	stage.add_child(sky)
	var light := DirectionalLight3D.new()
	light.rotation_degrees = Vector3(-40, -30, 0)
	light.light_energy = 1.7
	stage.add_child(light)
	var name := "Titanclaw_Magma_Crown_Game_Runtime" if use_game else "Titanclaw_Magma_Crown_Runtime"
	var path := "res://assets/aircraft/titanclaw/" + name + ".glb"
	var model := (load(path) as PackedScene).instantiate() as Node3D
	model.scale = Vector3.ONE * 0.075
	stage.add_child(model)
	var camera := Camera3D.new()
	stage.add_child(camera)
	camera.global_position = Vector3(9, 12, -27)
	camera.look_at(Vector3.ZERO, Vector3.UP)
	camera.current = true
	root.msaa_3d = Viewport.MSAA_2X
	await create_timer(1.5).timeout
	var frames: Array[float] = []
	var previous := Time.get_ticks_usec()
	for i in 100:
		await RenderingServer.frame_post_draw
		var now := Time.get_ticks_usec()
		frames.append((now - previous) * 0.001)
		previous = now
	frames.sort()
	print("ISOLATED ", name, " ", {"median_ms": frames[50], "p95_ms": frames[94],
		"draw_calls": RenderingServer.get_rendering_info(RenderingServer.RENDERING_INFO_TOTAL_DRAW_CALLS_IN_FRAME),
		"primitives": RenderingServer.get_rendering_info(RenderingServer.RENDERING_INFO_TOTAL_PRIMITIVES_IN_FRAME),
		"texture_bytes": RenderingServer.get_rendering_info(RenderingServer.RENDERING_INFO_TEXTURE_MEM_USED)})
	print("DEPENDENCIES ", ResourceLoader.get_dependencies(path))
	quit(0)
