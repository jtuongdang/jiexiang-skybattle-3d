extends SceneTree

const OUTPUT := "res://screenshots/titanclaw"
var online := false
var port := "18480"
var role := "TitanA"

func _initialize() -> void:
	for arg in OS.get_cmdline_user_args():
		if arg == "--visual-online": online = true
		elif arg.begins_with("--pilot="): role = arg.trim_prefix("--pilot=")
		elif arg.begins_with("--probe-port="): port = arg.trim_prefix("--probe-port=")
	call_deferred("run")

func run() -> void:
	create_timer(29.0).timeout.connect(func():
		printerr("Titanclaw visual probe timed out")
		quit(3))
	change_scene_to_file("res://scenes/hangar/HangarScene.tscn")
	await scene_changed
	await create_timer(0.45).timeout
	if online:
		await multiplayer()
	else:
		await hangar_views()
		await fly_offline()
	quit(0)

func button(name: String) -> Button:
	return current_scene.find_child(name, true, false) as Button

func press(name: String) -> void:
	button(name).pressed.emit()

func hangar_views() -> void:
	assert(button("BtnAircraft_titanclaw_magma_crown").button_pressed)
	assert(button("BtnSkipTitanclawIntro").visible)
	press("BtnSkipTitanclawIntro")
	await create_timer(0.6).timeout
	await shoot("01_hangar")
	print("PERF_DISPLAY ", await sample())
	var hangar := current_scene
	var camera := hangar.get("HangarCamera") as Camera3D
	var visuals: Node = hangar.get("FalconVisuals")
	var focus := hangar.find_child("FalconTurntablePivot", true, false) as Node3D
	var basis := focus.global_basis
	var target := focus.global_position
	hangar.set_process(false)
	var ui := hangar.find_child("HangarUiLayer", true, false) as CanvasLayer
	ui.hide()

	camera.global_position = target + basis * Vector3(1, 5.8, -36)
	camera.look_at(target + Vector3.UP * 1.2, Vector3.UP)
	await shoot("02_front_view")
	camera.global_position = target + basis * Vector3(0, 37, -8)
	camera.look_at(target, Vector3.FORWARD)
	await shoot("03_top_view")
	camera.global_position = target + basis * Vector3(1, 6.2, 34)
	camera.look_at(target, Vector3.UP)
	await shoot("04_rear_engines")
	var crown := target + basis * Vector3(0, 1.0, -10.7)
	camera.global_position = crown + basis * Vector3(3.7, 4.1, -6.8)
	camera.look_at(crown, Vector3.UP)
	await shoot("05_dragon_crown")

	camera.global_position = target + basis * Vector3(9, 12, -27)
	camera.look_at(target, Vector3.UP)
	await shoot("comparison_full")
	print("PERF_FIXED_FULL ", await sample())
	visuals.set("UseHangarMaterials", false)
	visuals.call("SetAircraftClass", 10)
	await create_timer(0.8).timeout
	await shoot("comparison_gameplay")
	print("PERF_FIXED_GAMEPLAY ", await sample())
	visuals.set("UseHangarMaterials", true)
	visuals.call("SetAircraftClass", 10)
	ui.show()
	hangar.set_process(true)

func fly_offline() -> void:
	press("BtnFreeFlight")
	press("BtnStartSelectedMode")
	await scene_changed
	await create_timer(0.55).timeout
	var player := current_scene.get_node("FalconX") as CharacterBody3D
	assert(player.get("SelectedClassId") == 10)
	assert(player.get_child_count() >= 10)
	player.global_position.y += 130.0
	await create_timer(0.38).timeout
	await shoot("06_free_flight")
	Input.action_press("boost")
	await create_timer(0.65).timeout
	await shoot("07_boost")
	Input.action_release("boost")
	push_key(KEY_R)
	await create_timer(2.10).timeout
	await shoot("08_omega_ability")
	print("FLAGS_OFFLINE camera/collision/class/boost/Omega captured")

func multiplayer() -> void:
	press("BtnEndlessAirspace")
	press("BtnStartSelectedMode")
	(current_scene.find_child("OnlineHostInput", true, false) as LineEdit).text = "127.0.0.1"
	(current_scene.find_child("OnlinePortInput", true, false) as LineEdit).text = port
	(current_scene.find_child("OnlineCallsignInput", true, false) as LineEdit).text = role
	press("BtnConnectOnline")
	await scene_changed
	var net := current_scene.get_node("OnlineClientController")
	while net.get("State") != 2:
		await create_timer(0.08).timeout
	var player := current_scene.get_node("FalconX") as CharacterBody3D
	assert(player.get("SelectedClassId") == 10)
	var start := player.global_position
	var remote: Node3D
	while remote == null:
		for child in net.get_children():
			if str(child.name).begins_with("RemoteSlot_") and child.get("AppearanceClass") == 10:
				remote = child
				break
		await create_timer(0.12).timeout
	assert(net.get("LatestServerTick") > 0)
	await create_timer(0.35).timeout
	assert(player.global_position.distance_to(start) > 10.0)
	print("FLAGS_ONLINE ", role, " class=", player.get("SelectedClassId"),
		" remote=", remote.name, " actor=", net.get("AssignedActorId"), " tick=", net.get("LatestServerTick"))
	if role == "TitanA":
		await create_timer(4.85).timeout
		assert((player.get_node("VisualRoot") as Node3D).visible)
		push_key(KEY_E)
		await create_timer(0.27).timeout
		assert(find_label(current_scene, "CROWN BẬT"))
		var midpoint := (player.global_position + remote.global_position) * 0.5
		var separation := player.global_position.distance_to(remote.global_position)
		var rig := current_scene.get_node("ChaseCameraRig")
		rig.set_physics_process(false)
		var camera := rig.get_node("Camera3D") as Camera3D
		camera.global_position = midpoint + Vector3(0.85, 0.35, 0.90) * maxf(90.0, separation)
		camera.look_at(midpoint, Vector3.UP)
		await shoot("09_multiplayer")
		print("FLAGS_REACTOR Crown confirmed by server snapshot")
	await create_timer(7.5 if role == "TitanB" else 0.1).timeout

func find_label(parent: Node, snippet: String) -> bool:
	if parent is Label and parent.text.contains(snippet): return true
	for child in parent.get_children():
		if find_label(child, snippet): return true
	return false

func push_key(key: Key) -> void:
	for pressed: bool in [true, false]:
		var event := InputEventKey.new()
		event.keycode = key
		event.physical_keycode = key
		event.pressed = pressed
		root.push_input(event, true)

func shoot(name: String) -> void:
	if DisplayServer.get_name() == "headless": return
	await RenderingServer.frame_post_draw
	var capture := root.get_texture().get_image()
	assert(capture.save_png(OUTPUT.path_join(name + ".png")) == OK)
	print("CAPTURE ", name, " ", capture.get_size())

func sample() -> Dictionary:
	var frames: Array[float] = []
	var previous := Time.get_ticks_usec()
	for i in 70:
		await RenderingServer.frame_post_draw
		var now := Time.get_ticks_usec()
		frames.append((now - previous) * 0.001)
		previous = now
	frames.sort()
	return {"median_ms": frames[35], "p95_ms": frames[66],
		"draw_calls": RenderingServer.get_rendering_info(RenderingServer.RENDERING_INFO_TOTAL_DRAW_CALLS_IN_FRAME),
		"primitives": RenderingServer.get_rendering_info(RenderingServer.RENDERING_INFO_TOTAL_PRIMITIVES_IN_FRAME),
		"texture_bytes": RenderingServer.get_rendering_info(RenderingServer.RENDERING_INFO_TEXTURE_MEM_USED)}
