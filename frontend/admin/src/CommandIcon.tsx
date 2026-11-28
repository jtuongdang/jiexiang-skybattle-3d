import type { CSSProperties } from 'react';

const paths = {
  plane: 'm21 3-6 18-4-8-8-4 18-6ZM11 13l5-5',
  pulse: 'M3 12h4l3-8 4 16 3-8h4',
  coins: 'M12 3c5 0 8 2 8 4s-3 4-8 4-8-2-8-4 3-4 8-4ZM4 7v5c0 2 3 4 8 4s8-2 8-4V7M4 12v5c0 2 3 4 8 4s8-2 8-4v-5',
  users: 'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2M16 3a4 4 0 0 1 0 8M22 21v-2a4 4 0 0 0-3-3.87M13 7a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z',
  sliders: 'M4 4v16M12 4v16M20 4v16M1 9h6M9 15h6M17 8h6',
  history: 'M3 11a9 9 0 1 1 2 7M3 4v7h7M12 7v5l3 2',
  refresh: 'M20 7a9 9 0 0 0-15-2L2 8m0-6v6h6M4 17a9 9 0 0 0 15 2l3-3m0 6v-6h-6',
  database: 'M20 6c0 2-4 3-8 3S4 8 4 6s4-3 8-3 8 1 8 3ZM4 6v6c0 2 4 3 8 3s8-1 8-3V6M4 12v6c0 2 4 3 8 3s8-1 8-3v-6',
  logout: 'M9 4H4v16h5M14 8l4 4-4 4M8 12h13',
  terminal: 'm4 6 6 6-6 6M13 18h7',
  play: 'm8 4 12 8-12 8V4Z',
  stop: 'M5 5h14v14H5z',
  close: 'm6 6 12 12M6 18 18 6',
  alert: 'm12 3 10 18H2L12 3Zm0 5v5m0 3v1',
  clock: 'M12 7v5l3 2M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0Z',
  arrow: 'M5 12h14m-5-5 5 5-5 5',
} as const;

export type CommandIconName = keyof typeof paths;
export function CommandIcon({ name, size = 16, style }: { name: CommandIconName; size?: number; style?: CSSProperties }) {
  return <svg className="command-icon" width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true" style={style}><path d={paths[name]} /></svg>;
}
