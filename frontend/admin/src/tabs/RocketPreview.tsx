import { useEffect, useRef, useState } from 'react';
import * as Three from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import type { RocketModel } from './RocketManagementTab';

export default function RocketPreview({ model, motion }: {
  model: RocketModel;
  motion: boolean;
}) {
  const stage = useRef<HTMLDivElement>(null);
  const settings = useRef({ model, motion });
  settings.current = { model, motion };
  const [status, setStatus] = useState('Đang tải mô hình 3D…');

  useEffect(() => {
    const element = stage.current;
    if (!element || !model.assetHash) {
      setStatus('Chọn tệp GLB để xem trước.');
      return;
    }
    setStatus('Đang tải mô hình 3D…');
    let renderer: Three.WebGLRenderer;
    try {
      renderer = new Three.WebGLRenderer({ antialias: true });
    } catch {
      setStatus('Trình duyệt không mở được WebGL.');
      return;
    }
    renderer.setPixelRatio(Math.min(devicePixelRatio, 1.75));
    element.appendChild(renderer.domElement);
    const scene = new Three.Scene();
    scene.background = new Three.Color('#142236');
    const pmrem = new Three.PMREMGenerator(renderer);
    const room = new RoomEnvironment();
    const environment = pmrem.fromScene(room, .1);
    scene.environment = environment.texture;
    room.dispose();
    pmrem.dispose();
    const camera = new Three.PerspectiveCamera(38, 1, 0.05, 120);
    const controls = new OrbitControls(camera, renderer.domElement);
    controls.enableDamping = true;
    controls.minDistance = 0.75;
    controls.maxDistance = 60;
    camera.position.set(6, 3, 7);
    scene.add(new Three.HemisphereLight(0xb9dfff, 0x27303b, 2.7));
    const key = new Three.DirectionalLight(0xffe6c5, 3);
    key.position.set(4, 8, 1);
    scene.add(key);
    const root = new Three.Group();
    const holder = new Three.Group();
    root.add(holder);
    scene.add(root);
    const flame = new Three.Mesh(new Three.SphereGeometry(.24, 12, 6), new Three.MeshBasicMaterial());
    root.add(flame);
    const smoke = Array.from({ length: 8 }, () => {
      const particle = new Three.Mesh(flame.geometry, new Three.MeshBasicMaterial({ color: 0x8c9cac, transparent: true, depthWrite: false }));
      root.add(particle);
      return particle;
    });

    let active = true;
    let frame = 0;
    let loaded: Three.Object3D | undefined;
    const disposeModel = (object: Three.Object3D) => {
      const textures = new Set<Three.Texture>();
      const materials = new Set<Three.Material>();
      const geometries = new Set<Three.BufferGeometry>();
      object.traverse(node => {
        if (!(node instanceof Three.Mesh)) return;
        geometries.add(node.geometry);
        for (const material of [node.material].flat() as Three.Material[]) {
          materials.add(material);
          for (const value of Object.values(material)) if (value instanceof Three.Texture) textures.add(value);
        }
      });
      textures.forEach(texture => texture.dispose());
      materials.forEach(material => material.dispose());
      geometries.forEach(geometry => geometry.dispose());
    };
    const abort = new AbortController();
    const payload = fetch('/api/rockets/assets/' + model.assetHash, { signal: abort.signal }).then(response => {
      if (!response.ok) throw new Error('Không tải được GLB.');
      return response.arrayBuffer();
    });
    void payload.then(buffer => new GLTFLoader().parseAsync(buffer, '')).then(gltf => {
      if (!active) {
        disposeModel(gltf.scene);
        return;
      }
      loaded = gltf.scene;
      holder.add(loaded);
      const bounds = new Three.Box3().setFromObject(loaded);
      const size = bounds.getSize(new Three.Vector3());
      const distance = Math.max(0.75, size.length()) * 1.7;
      camera.position.set(distance * .85, distance * .29, distance * .58);
      controls.target.copy(bounds.getCenter(new Three.Vector3()));
      controls.update();
      setStatus('');
    }).catch(() => { if (active) setStatus('Không thể hiển thị GLB này.'); });

    const resize = new ResizeObserver(() => {
      const width = Math.max(1, element.clientWidth);
      const height = Math.max(1, element.clientHeight);
      renderer.setSize(width, height, false);
      camera.aspect = width / height;
      camera.updateProjectionMatrix();
    });
    resize.observe(element);
    const bounds = new Three.Box3();
    const tick = (millis: number) => {
      const { model: current, motion: moving } = settings.current;
      holder.rotation.set(...([current.rotation.x, current.rotation.y, current.rotation.z].map(Three.MathUtils.degToRad) as [number, number, number]), 'YXZ');
      holder.position.set(current.offset.x, current.offset.y, current.offset.z);
      holder.scale.setScalar(current.scale);
      const time = millis / 1000;
      root.position.z = 0;
      const tail = loaded ? bounds.setFromObject(holder).max.z : 0;
      root.position.z = moving ? .5 * Math.sin(time * 3) : 0;
      flame.visible = !!loaded && current.effects.glow > 0;
      flame.material.color.set(current.effects.color).multiplyScalar(Math.max(.15, current.effects.glow));
      flame.position.z = tail + .28;
      flame.scale.z = 2 + (moving ? .4 * Math.sin(time * 20) : 0);
      smoke.forEach((particle, index) => {
        const age = (time * 2 + index / smoke.length) % 1;
        particle.visible = !!loaded && moving && current.effects.smoke;
        particle.position.set(0, age * .15, tail + .55 + age * 2.5);
        particle.scale.setScalar(.4 + age * 1.8);
        particle.material.opacity = (1 - age) * .22;
      });
      controls.update();
      renderer.render(scene, camera);
      frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    return () => {
      active = false;
      abort.abort();
      cancelAnimationFrame(frame);
      resize.disconnect();
      controls.dispose();
      if (loaded) disposeModel(loaded);
      smoke.forEach(particle => particle.material.dispose());
      flame.material.dispose();
      flame.geometry.dispose();
      environment.dispose();
      renderer.dispose();
      renderer.forceContextLoss();
      renderer.domElement.remove();
    };
  }, [model.assetHash]);

  return <div className="rocket-viewer" aria-label="Xem trước rocket 3D">
    <div className="rocket-canvas" ref={stage} />
    {status && <p role="status">{status}</p>}
  </div>;
}
