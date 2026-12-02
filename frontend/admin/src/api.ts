import type { WarshipBalance } from './tabs/WarshipBalanceEditor';

export interface AdminUser {
  username: string;
  role: string;
  expiresAtUtc: string;
}

export interface ServerTelemetryView {
  healthState: 'live' | 'stale' | 'unreachable';
  statusMessage: string;
  statusFilePath: string;
  observedUtc: string | null;
  ageSeconds: number | null;
  playersOnline: number;
  pendingHandshakes: number;
  uptimeSeconds: number;
  idleSeconds: number;
  idleAutoStopEnabled: boolean;
  shuttingDown: boolean;
}

export interface PrivateRoomStanding {
  actorId: number;
  callsign: string;
  alive: boolean;
  kills: number;
  place: number;
}

export interface PrivateRoomStatus {
  isLocked?: boolean | null;
  ok: boolean;
  serverReachable: boolean;
  message: string;
  code: string;
  port: number;
  phase: 'closed' | 'waiting' | 'playing' | 'finished' | 'offline';
  players: number;
  capacity: number;
  secondsLeft: number;
  winnerActorId: number;
  standings: PrivateRoomStanding[];
}

export interface PublicRoomStatus {
  roomId: string;
  mode: string;
  host: string;
  port: number;
  capacity: number;
  players: number;
  reservations: number;
  accepting: boolean;
}

export interface DashboardPayload {
  serverTimeUtc: string;
  dominationServer: ServerTelemetryView;
  privateRoom: PrivateRoomStatus;
  publicRooms?: PublicRoomStatus[];
  databaseSummary: {
    totalPlayers: number;
    totalMatches: number;
    totalCoinsCirculating: number;
    activeConfigVersion: number;
    provider: string;
  };
}

export interface AircraftCatalogRow {
  aircraftCode: string;
  classId: number;
  displayName: string;
  roleSubtitle: string;
  accentHex: string;
  acquisitionMode: 'Free' | 'Coins' | 'Diamonds' | 'AdminGrantOnly';
  coinPrice: number;
  diamondPrice: number;
  speedRating: number;
  firepowerRating: number;
  defenseRating: number;
  agilityRating: number;
  updatedAtUtc: string;
}

export interface EconomySettings {
  winCoins: number;
  drawCoins: number;
  lossCoins: number;
  perKillCoins: number;
  maxRewardPerMatch: number;
  updatedBy: string;
  updatedAtUtc: string;
}

export interface LevelTier {
  level: number;
  xpRequired: number;
  hpBonusPct: number;
  shieldBonusPct: number;
  damageBonusPct: number;
  speedBonusPct: number;
  coinReward: number;
  diamondReward: number;
  title: string;
}

export interface LevelProgressionConfig {
  revision: number;
  maxLevel: number;
  levels: LevelTier[];
  updatedBy: string;
  updatedAtUtc: string;
}

export interface PrivateRoomPolicy {
  allowPlayerCreate: boolean;
  maxPlayersCap: number;
  cooldownSeconds: number;
  maxCreationsPerHourPerPlayer: number;
  allowHostStart: boolean;
  allowHostLock: boolean;
  blockedPlayerIds: string[];
  updatedBy: string;
  updatedAtUtc: string;
}

export interface PrivateRoomHostInfo {
  code: string;
  hostPlayerId: string;
  hostCallsign: string;
  createdByRole: 'Admin' | 'Player';
  createdAtUtc: string;
}

export interface PrivateRoomActivityEntry {
  timeUtc: string;
  action: string;
  code: string;
  actorId: string;
  actorCallsign: string;
  actorRole: string;
  capacity: number;
  ok: boolean;
  summary: string;
}

export interface PrivateRoomGovernance {
  policy: PrivateRoomPolicy;
  activeHost: PrivateRoomHostInfo | null;
  recentActivity: PrivateRoomActivityEntry[];
}

export interface PlayerProfile {
  playerId: string;
  callsign: string;
  coinBalance: number;
  diamondBalance: number;
  selectedAircraftCode: string;
  createdAtUtc: string;
  lastSeenAtUtc: string;
}

export interface AdminPlayerSummary extends PlayerProfile {
  email: string | null;
  authProvider: 'Google' | 'EmailOtp' | null;
  desktopApproved: number;
  desktopPending: number;
  desktopBlocked: number;
}

export interface OwnershipRecord {
  aircraftCode: string;
  source: string;
  grantedBy: string;
  reason: string;
  acquiredAtUtc: string;
  isRevoked: boolean;
  revokedAtUtc: string | null;
  revokedBy: string | null;
  revokeReason: string | null;
}

export interface CoinTransaction {
  transactionId: string;
  playerId: string;
  idempotencyKey: string;
  transactionType: string;
  amountDelta: number;
  balanceAfter: number;
  referenceType: string;
  referenceId: string;
  reason: string;
  actor: string;
  createdAtUtc: string;
}

export interface DiamondTransaction {
  transactionId: string;
  playerId: string;
  sequenceNo: number;
  idempotencyKey: string;
  transactionType: string;
  amountDelta: number;
  balanceAfter: number;
  referenceType: string;
  referenceId: string;
  reason: string;
  actor: string;
  prevHash: string;
  entryHash: string;
  createdAtUtc: string;
}

export interface DiamondLedgerIntegrity {
  valid: boolean;
  totalEntries: number;
  computedBalance: number;
  storedBalance: number;
  latestHash: string;
  failureReason: string | null;
}

export interface DiamondPack {
  id: string;
  diamonds: number;
  bonusDiamonds: number;
  priceLabel: string;
  tag: string;
}

export interface MonetizationPromotion {
  promoKey: string;
  revision: number;
  enabled: boolean;
  badgeText: string;
  title: string;
  subtitle: string;
  featuredAircraftCode: string;
  bonusDiamonds: number;
  discountPercent: number;
  priceLabel: string;
  originalPriceLabel: string;
  ctaLabel: string;
  contactInstruction: string;
  startsAtUtc: string | null;
  endsAtUtc: string | null;
  packs: DiamondPack[];
  updatedBy: string;
  updatedAtUtc: string;
}

export interface PlayerDetailResponse {
  player: PlayerProfile;
  googleProfile?: {
    email: string;
    emailVerified: boolean;
    authProvider?: 'Google' | 'EmailOtp';
    googleName: string;
    lastSignInAtUtc: string;
    lastCallsignAtUtc: string | null;
    nextCallsignChangeAtUtc: string | null;
  } | null;
  callsignHistory?: { previousCallsign: string | null; callsign: string; changedAtUtc: string }[];
  ownedAircraftCodes: string[];
  ownershipHistory: OwnershipRecord[];
  transactions: CoinTransaction[];
  diamondTransactions?: DiamondTransaction[];
  diamondIntegrity?: DiamondLedgerIntegrity;
}

export interface AircraftLaserStats {
  chargeSeconds: number;
  maxDurationSeconds: number;
  damagePerSecond: number;
  maxRangeMeters: number;
}

export interface HeavyAircraftTuning {
  lockSeconds: number;
  rocketDamageMultiplier: number;
  cooldownSeconds: number;
  pulseSeconds: number;
  rangeMeters: number;
  beamScale: number;
  electricity: number;
  color: string;
  nozzleScale: number;
  plumeScale: number;
  boostMultiplier: number;
}

export interface AircraftSimulationStats {
  aircraftCode: string;
  classId: number;
  abilityKind: number;
  abilityName: string;
  abilityHudShortName: string;
  abilityDescription: string;
  abilityDurationSeconds: number;
  abilityCooldownSeconds: number;
  maxHealth: number;
  maxShield: number;
  gunDamage: number;
  gunFireInterval: number;
  maxMissileCharges: number;
  missileLockAcquireSeconds: number;
  minSpeed: number;
  maxThrottleSpeed: number;
  boostMaxSpeed: number;
  acceleration: number;
  deceleration: number;
  boostAcceleration: number;
  pitchSpeedDeg: number;
  yawSpeedDeg: number;
  rollSpeedDeg: number;
  angularResponsiveness: number;
  rollResponsiveness: number;
  mouseTurnBankAngleDeg: number;
  laser?: AircraftLaserStats | null;
  heavy?: HeavyAircraftTuning | null;
}

export interface StatsVersionFull {
  header: {
    versionNumber: number;
    status: 'Published' | 'Draft' | 'Archived';
    isActivePublished: boolean;
    title: string;
    notes: string;
    createdBy: string;
    createdAtUtc: string;
    publishedBy: string | null;
    publishedAtUtc: string | null;
  };
  items: AircraftSimulationStats[];
  warships?: WarshipBalance | null;
}

export interface LeaderboardEntry {
  rank: number;
  playerId: string;
  callsign: string;
  matchesPlayed: number;
  wins: number;
  draws: number;
  losses: number;
  totalKills: number;
  totalDeaths: number;
  kdRatio: number;
  winRatePct: number;
  ratingPoints: number;
  totalCoinsEarned: number;
  lastPlayedAtUtc: string;
}

export interface MatchHistoryItem {
  matchId: string;
  mode: string;
  configVersion: number;
  outcome: string;
  blueScore: number;
  redScore: number;
  durationSeconds: number;
  startedAtUtc: string;
  endedAtUtc: string;
  players: {
    playerId: string;
    callsign: string;
    teamId: number;
    aircraftCode: string;
    kills: number;
    deaths: number;
    won: boolean;
    drew: boolean;
    coinsAwarded: number;
  }[];
}

export interface AuditLogItem {
  auditId: string;
  adminUsername: string;
  action: string;
  targetType: string;
  targetId: string;
  reason: string;
  success: boolean;
  resultSummary: string;
  payloadJson: string;
  ipAddress: string;
  createdAtUtc: string;
}

const TOKEN_STORAGE_KEY = 'sb3d_admin_token';

export interface ApiFailure {
  title: string;
  message: string;
  path: string;
  method: string;
  status?: number;
  occurredAt: string;
}

export const API_FAILURE_EVENT = 'sb3d:api-failure';
export const API_RECOVERED_EVENT = 'sb3d:api-recovered';

export function getSavedAdminToken(): string | null {
  return sessionStorage.getItem(TOKEN_STORAGE_KEY);
}

export function saveAdminToken(token: string | null): void {
  if (token) sessionStorage.setItem(TOKEN_STORAGE_KEY, token);
  else sessionStorage.removeItem(TOKEN_STORAGE_KEY);
}

export async function apiFetch<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  if (init.body && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  const tok = getSavedAdminToken();
  if (tok && !headers.has('Authorization')) {
    headers.set('Authorization', `Bearer ${tok}`);
  }

  const timeout = AbortSignal.timeout(12_000);
  try {
    const resp = await fetch(path, {
      ...init,
      headers,
      signal: init.signal ? AbortSignal.any([init.signal, timeout]) : timeout,
      credentials: 'same-origin'
    });
    const data = await resp.json().catch((error) => {
      if (init.signal?.aborted || timeout.aborted) throw error;
      if (resp.ok) {
        const invalid = new Error('API trả về dữ liệu không đúng định dạng JSON.');
        (invalid as Error & { status?: number }).status = resp.status;
        throw invalid;
      }
      return {};
    });
    if (!resp.ok) {
      if (resp.status === 401 && tok === getSavedAdminToken()) saveAdminToken(null);
      const err = new Error(data?.message || `API trả về HTTP ${resp.status}.`);
      (err as Error & { status?: number }).status = resp.status;
      throw err;
    }
    window.dispatchEvent(new CustomEvent(API_RECOVERED_EVENT, { detail: { path, method: init.method ?? 'GET' } }));
    return data as T;
  } catch (cause) {
    if (init.signal?.aborted) throw cause;
    const status = (cause as Error & { status?: number }).status;
    const timedOut = timeout.aborted;
    const err = timedOut ? new Error('API Endpoint timeout sau 12 giây. Kiểm tra kết nối rồi cập nhật lại trạng thái trước khi gửi lệnh mới.') : cause as Error;
    const failure: ApiFailure = {
      title: status === 401 ? 'Phiên quản trị đã hết hạn' : timedOut ? 'API Endpoint timeout' : status ? 'API không thể hoàn tất yêu cầu' : 'Mất kết nối tới Admin API',
      message: status || timedOut ? err.message : 'Không nhận được phản hồi. Kiểm tra API, mạng hoặc proxy kết nối.',
      path, method: init.method ?? 'GET', status, occurredAt: new Date().toISOString()
    };
    if (status !== 401 || getSavedAdminToken() === null) {
      window.dispatchEvent(new CustomEvent<ApiFailure>(API_FAILURE_EVENT, { detail: failure }));
    }
    throw err;
  }
}
