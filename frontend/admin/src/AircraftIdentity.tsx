import { titanclawCode } from './titanclawPresets';

export function AircraftIdentity({ code, name }: { code: string; name?: string }) {
  if (code !== titanclawCode) return null;
  return (
    <figure className="aircraft-identity">
      <img src="/admin/aircraft/titanclaw-magma-crown.png"
        alt="TITANCLAW-X Ω với đầu giáp Dragon Crown, thân dài và ba cụm động cơ"
        width="640" height="360" />
      <figcaption>
        <strong>{name ?? 'TITANCLAW-X Ω'}</strong>
        <span>Magma Dragon Crown · Omega Supreme Class</span>
      </figcaption>
    </figure>
  );
}
