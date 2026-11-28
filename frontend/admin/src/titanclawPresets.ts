import { AircraftSimulationStats } from './api';

export const titanclawCode = 'titanclaw_magma_crown';

export const titanclawPresets: {
  name: string;
  description: string;
  stats: Partial<AircraftSimulationStats>;
}[] = [
  {
    name: 'Cân bằng',
    description: '1.900 máu · 620 khiên · Boost 1.512 km/h',
    stats: {
      maxHealth: 1900, maxShield: 620, gunDamage: 51, gunFireInterval: 0.105,
      maxMissileCharges: 2, missileLockAcquireSeconds: 1.7,
      minSpeed: 46, maxThrottleSpeed: 260, boostMaxSpeed: 420,
      acceleration: 37, deceleration: 28, boostAcceleration: 111,
      pitchSpeedDeg: 52, yawSpeedDeg: 34, rollSpeedDeg: 92,
      angularResponsiveness: 3.7, rollResponsiveness: 4.2, mouseTurnBankAngleDeg: 26,
      abilityDurationSeconds: 6, abilityCooldownSeconds: 10
    }
  },
  {
    name: 'Tinh nhuệ',
    description: '8.000 máu · 4.000 khiên · Boost 1.980 km/h',
    stats: {
      maxHealth: 8000, maxShield: 4000, gunDamage: 180, gunFireInterval: 0.075,
      maxMissileCharges: 4, missileLockAcquireSeconds: 0.8,
      minSpeed: 46, maxThrottleSpeed: 330, boostMaxSpeed: 550,
      acceleration: 65, deceleration: 50, boostAcceleration: 165,
      pitchSpeedDeg: 60, yawSpeedDeg: 40, rollSpeedDeg: 100,
      angularResponsiveness: 3.7, rollResponsiveness: 4.2, mouseTurnBankAngleDeg: 26,
      abilityDurationSeconds: 6, abilityCooldownSeconds: 10
    }
  },
  {
    name: 'Tối thượng',
    description: '20.000 máu · 12.000 khiên · Boost 2.400 km/h',
    stats: {
      maxHealth: 20000, maxShield: 12000, gunDamage: 420, gunFireInterval: 0.05,
      maxMissileCharges: 8, missileLockAcquireSeconds: 0.35,
      minSpeed: 46, maxThrottleSpeed: 1400 / 3.6, boostMaxSpeed: 2400 / 3.6,
      acceleration: 95, deceleration: 75, boostAcceleration: 220,
      pitchSpeedDeg: 68, yawSpeedDeg: 48, rollSpeedDeg: 110,
      angularResponsiveness: 3.7, rollResponsiveness: 4.2, mouseTurnBankAngleDeg: 26,
      abilityDurationSeconds: 6, abilityCooldownSeconds: 10
    }
  }
];
