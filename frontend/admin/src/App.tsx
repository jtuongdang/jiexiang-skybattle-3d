import { useEffect, useRef, useState } from 'react';
import { AdminUser, API_FAILURE_EVENT, API_RECOVERED_EVENT, ApiFailure, apiFetch, saveAdminToken } from './api';
import { CommandIcon, CommandIconName } from './CommandIcon';
import { FailureBanner } from './FailureBanner';
import { useCommandData } from './commandData';
import { initAccessibleFormValidation } from './a11yForms';
import { OperationsTab } from './tabs/OperationsTab';
import { SurvivalMapTab } from './tabs/SurvivalMapTab';
import { PaymentsTab } from './tabs/PaymentsTab';
import { NoticesTab } from './tabs/NoticesTab';
import { EconomyTab } from './tabs/EconomyTab';
import { PlayersTab } from './tabs/PlayersTab';
import { AircraftManagementTab } from './tabs/AircraftManagementTab';
import { HistoryAuditTab } from './tabs/HistoryAuditTab';

import { RocketManagementTab } from './tabs/RocketManagementTab';

type TabKey = 'ops' | 'survival-map' | 'economy' | 'payments' | 'notices' | 'players' | 'stats' | 'rockets' | 'history';

const TABS: { key: TabKey; label: string; icon: CommandIconName }[] = [
  { key: 'ops', label: 'Vận hành & Phòng riêng', icon: 'pulse' },
  { key: 'stats', label: 'Máy bay, Drone & Chiến hạm', icon: 'plane' },
  { key: 'survival-map', label: 'Bản đồ Survival', icon: 'plane' },
  { key: 'economy', label: 'Kinh tế, Kim Cương & Ưu đãi', icon: 'coins' },
  { key: 'payments', label: 'Đơn nạp & Hỗ trợ', icon: 'coins' },
  { key: 'notices', label: 'Thông báo & Phiên bản', icon: 'alert' },
  { key: 'players', label: 'Tài khoản & Kho', icon: 'users' },
  { key: 'rockets', label: 'Rocket Management', icon: 'plane' },
  { key: 'history', label: 'Xếp hạng, Lịch sử & Audit', icon: 'history' }
];

export function App() {
  const [admin, setAdmin] = useState<AdminUser | null>(null);
  const [checkingAuth, setCheckingAuth] = useState(true);
  const [activeTab, setActiveTab] = useState<TabKey>('ops');
  const command = useCommandData(!!admin);
  const [failure, setFailure] = useState<ApiFailure | null>(null);
  const dismissedFailure = useRef<string | null>(null);

  useEffect(() => {
    if (!admin) return;
    const onFailure = (event: Event) => {
      const next = (event as CustomEvent<ApiFailure>).detail;
      if (next.status === 401) {
        setLoginError('Phiên quản trị đã hết hạn. Vui lòng đăng nhập lại.');
        setAdmin(null);
        return;
      }
      const key = `${next.path}:${next.status ?? next.title}`;
      if (dismissedFailure.current === key) return;
      setFailure(previous => previous?.path === next.path && previous.title === next.title && previous.message === next.message ? previous : next);
    };
    const onRecovered = (event: Event) => {
      const { path, method } = (event as CustomEvent<Pick<ApiFailure, 'path' | 'method'>>).detail;
      setFailure(previous => previous?.path === path && previous.method === method ? null : previous);
      if (dismissedFailure.current?.startsWith(`${path}:`)) dismissedFailure.current = null;
    };
    window.addEventListener(API_FAILURE_EVENT, onFailure);
    window.addEventListener(API_RECOVERED_EVENT, onRecovered);
    return () => {
      window.removeEventListener(API_FAILURE_EVENT, onFailure);
      window.removeEventListener(API_RECOVERED_EVENT, onRecovered);
    };
  }, [admin]);

  // Login form state
  const [username, setUsername] = useState('admin');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [loginError, setLoginError] = useState<string | null>(null);
  const [loggingIn, setLoggingIn] = useState(false);

  const tabRefs = useRef<Record<TabKey, HTMLButtonElement | null>>({
    ops: null,
    'survival-map': null,
    economy: null,
    payments: null,
    notices: null,
    players: null,
    stats: null,
    rockets: null,
    history: null
  });
  const panelRefs = useRef<Record<TabKey, HTMLDivElement | null>>({
    ops: null,
    'survival-map': null,
    economy: null,
    payments: null,
    notices: null,
    players: null,
    stats: null,
    rockets: null,
    history: null
  });

  useEffect(() => {
    initAccessibleFormValidation();
    apiFetch<{ ok: boolean; user: AdminUser }>('/api/admin/auth/me')
      .then((res) => setAdmin(res.user))
      .catch(() => setAdmin(null))
      .finally(() => setCheckingAuth(false));
  }, []);

  // Sync hidden="until-found" and beforematch for find-in-page tab switching
  useEffect(() => {
    if (!admin) return;
    const cleanups: (() => void)[] = [];
    for (const t of TABS) {
      const panel = panelRefs.current[t.key];
      const tabBtn = tabRefs.current[t.key];
      if (!panel) continue;

      if (t.key === activeTab) {
        panel.removeAttribute('hidden');
        tabBtn?.setAttribute('focusgroupstart', '');
        tabBtn?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
      } else {
        panel.setAttribute('hidden', 'until-found');
        tabBtn?.removeAttribute('focusgroupstart');
      }

      const onBeforeMatch = () => setActiveTab(t.key);
      panel.addEventListener('beforematch', onBeforeMatch);
      cleanups.push(() => panel.removeEventListener('beforematch', onBeforeMatch));
    }
    return () => cleanups.forEach((fn) => fn());
  }, [admin, activeTab]);

  const handleLogin = async (e: React.FormEvent) => {
    e.preventDefault();
    setLoggingIn(true);
    setLoginError(null);
    try {
      const res = await apiFetch<{ ok: boolean; token: string; user: AdminUser }>('/api/admin/auth/login', {
        method: 'POST',
        body: JSON.stringify({ username, password })
      });
      saveAdminToken(res.token);
      setFailure(null);
      dismissedFailure.current = null;
      setAdmin(res.user);
      setPassword('');
    } catch (err) {
      setLoginError((err as Error).message);
    } finally {
      setLoggingIn(false);
    }
  };

  const handleLogout = async () => {
    try {
      await apiFetch('/api/admin/auth/logout', { method: 'POST' });
    } catch {
      // Ignore logout network error
    }
    saveAdminToken(null);
    setFailure(null);
    setAdmin(null);
  };

  const handleTabKeyDown = (e: React.KeyboardEvent, idx: number) => {
    let nextIdx = -1;
    if (e.key === 'ArrowRight') nextIdx = (idx + 1) % TABS.length;
    else if (e.key === 'ArrowLeft') nextIdx = (idx - 1 + TABS.length) % TABS.length;
    else if (e.key === 'Home') nextIdx = 0;
    else if (e.key === 'End') nextIdx = TABS.length - 1;

    if (nextIdx >= 0) {
      e.preventDefault();
      const target = TABS[nextIdx];
      tabRefs.current[target.key]?.focus();
      setActiveTab(target.key);
    }
  };

  if (checkingAuth) {
    return (
      <main className="app-shell">
        <p role="status">Đang kiểm tra phiên đăng nhập Quản trị viên...</p>
      </main>
    );
  }

  if (!admin) {
    return (
      <main className="app-shell">
        <section className="card login-container" aria-labelledby="admin-login-heading">
          <h1 id="admin-login-heading" className="brand-title" style={{ marginBlockEnd: '0.35rem' }}>
            SKYBATTLE 3D · TRANG QUẢN TRỊ
          </h1>
          <p className="brand-sub" style={{ marginBlockEnd: '1.25rem' }}>
            Đăng nhập bằng tài khoản Quản trị viên (kiểm tra quyền ở backend &amp; ghi nhật ký Audit Log).
          </p>

          {loginError && (
            <div role="alert" className="alert-banner alert-err">
              {loginError}
            </div>
          )}

          <form action="/api/admin/auth/login" method="POST" onSubmit={handleLogin} aria-labelledby="admin-login-heading">
            <div className="field">
              <label htmlFor="admin-username">Tên đăng nhập Quản trị</label>
              <input
                type="text"
                id="admin-username"
                name="username"
                required
                autoComplete="username"
                autoCorrect="off"
                autoCapitalize="none"
                spellCheck={false}
                enterKeyHint="next"
                value={username}
                data-error="admin-user-err"
                onChange={(e) => setUsername(e.target.value)}
              />
              <div id="admin-user-err" className="error-msg">
                <span role="img" aria-label="Lỗi">❌</span> Nhập tên đăng nhập quản trị.
              </div>
            </div>

            <div className="field">
              <div className="btn-row" style={{ justifyContent: 'space-between' }}>
                <label htmlFor="admin-password">Mật khẩu</label>
                <button
                  type="button"
                  className="btn"
                  style={{ minBlockSize: '36px', padding: '0.25rem 0.65rem', fontSize: '0.84rem' }}
                  aria-pressed={showPassword}
                  aria-describedby="pw-toggle-warn"
                  onClick={() => setShowPassword((v) => !v)}
                >
                  {showPassword ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                </button>
              </div>
              <span id="pw-toggle-warn" className="visually-hidden">
                Lưu ý: bật tùy chọn này sẽ hiển thị mật khẩu trực tiếp trên màn hình.
              </span>
              <input
                type={showPassword ? 'text' : 'password'}
                id="admin-password"
                name="password"
                required
                autoComplete="current-password"
                enterKeyHint="done"
                value={password}
                data-error="admin-pw-err"
                onChange={(e) => setPassword(e.target.value)}
              />
              <div id="admin-pw-err" className="error-msg">
                <span role="img" aria-label="Lỗi">❌</span> Nhập mật khẩu quản trị viên.
              </div>
            </div>

            <button type="submit" className="btn btn-primary" style={{ inlineSize: '100%' }} disabled={loggingIn}>
              {loggingIn ? 'Đang xác thực...' : 'Đăng nhập Quản trị'}
            </button>
          </form>
        </section>
      </main>
    );
  }

  return (
    <div className="app-shell command-shell">
      <header className="top-header">
        <div className="command-brand">
          <span className="brand-mark"><CommandIcon name="plane" size={20} /></span>
          <h1 className="brand-title">SKYBATTLE 3D <span>· LIVE-OPS COMMAND</span></h1>
        </div>
        <div className="header-tools">
          <div className={`database-connection ${command.connected ? 'connected' : 'disconnected'}`} title="Kết nối được xác nhận qua truy vấn tổng quan CSDL. Độ trễ hiển thị là toàn bộ yêu cầu API, không phải ping SQL.">
            <CommandIcon name="database" />
            <span className="database-name">{command.data?.databaseSummary.provider === 'SqlServer' ? 'Azure SQL' : command.data?.databaseSummary.provider ?? 'CSDL'}</span>
            <span className="status-dot" />
            <strong>{command.connected ? 'Connected' : command.lastReceived ? 'Disconnected' : command.refreshing ? 'Connecting' : 'Chưa kết nối'}</strong>
            <span className="mono">API {command.latency == null ? '—' : command.latency} ms</span>
          </div>
          <button type="button" className="btn refresh-button" onClick={command.refresh} aria-busy={command.refreshing}>
            <CommandIcon name="refresh" /> Làm mới dữ liệu
          </button>
          <span className="badge admin-badge" title={admin.username}><CommandIcon name="users" size={14} /> Admin</span>
          <button type="button" className="btn btn-quiet" onClick={handleLogout}><CommandIcon name="logout" /> Đăng xuất</button>
        </div>
      </header>

      <div
        role="tablist"
        aria-orientation="vertical"
        {...({ focusgroup: 'tablist nomemory' } as Record<string, string>)}
        aria-label="Phân hệ quản trị SkyBattle 3D"
        className="admin-tablist"
      >
        <div className="sidebar-section-label">LIVE-OPS MODULES</div>
        {TABS.map((t, idx) => {
          const selected = activeTab === t.key;
          return (
            <button
              key={t.key}
              ref={(el) => {
                tabRefs.current[t.key] = el;
              }}
              type="button"
              role="tab"
              id={`tab-${t.key}`}
              aria-controls={`panel-${t.key}`}
              aria-selected={selected}
              tabIndex={selected ? 0 : -1}
              onClick={() => setActiveTab(t.key)}
              onKeyDown={(e) => handleTabKeyDown(e, idx)}
            >
              <CommandIcon name={t.icon} />
              {t.label}
              {t.key !== 'survival-map' && t.key !== 'stats' && <span className="tab-count" title={t.key === 'ops' ? 'Số tiến trình đang phản hồi' : t.key === 'history' ? 'Tổng số trận trong CSDL' : 'Số bản ghi'}>{({
                ops: command.data ? Number(command.data.dominationServer.healthState === 'live') + Number(command.data.privateRoom.serverReachable) : undefined,
                payments: undefined, notices: undefined, economy: command.counts.aircraft,
                players: command.data?.databaseSummary.totalPlayers,
                rockets: undefined,
                history: command.data?.databaseSummary.totalMatches
              })[t.key] ?? '—'}</span>}
            </button>
          );
        })}
      </div>

      <main className="command-main" id="command-main">
        {failure && <FailureBanner failure={failure} busy={command.refreshing} onRetry={() => {
          // Retry reads only; a failed mutation may already have reached the server.
          dismissedFailure.current = null;
          setFailure(null);
          command.refresh();
        }} onDismiss={() => {
          dismissedFailure.current = `${failure.path}:${failure.status ?? failure.title}`;
          setFailure(null);
        }} />}
        <div
          ref={(el) => {
            panelRefs.current.ops = el;
          }}
          role="tabpanel"
          id="panel-ops"
          aria-labelledby="tab-ops"
          hidden={activeTab !== 'ops'}
        >
          <OperationsTab command={command} onOpenAircraft={() => {
            setActiveTab('stats');
            tabRefs.current.stats?.focus();
          }} />
        </div>

        <div ref={el => { panelRefs.current['survival-map'] = el; }} role="tabpanel"
          id="panel-survival-map" aria-labelledby="tab-survival-map" hidden={activeTab !== 'survival-map'}>
          {activeTab === 'survival-map' && <SurvivalMapTab />}
        </div>

        <div
          ref={(el) => {
            panelRefs.current.economy = el;
          }}
          role="tabpanel"
          id="panel-economy"
          aria-labelledby="tab-economy"
          hidden={activeTab !== 'economy'}
        >
          <EconomyTab active={activeTab === 'economy'} />
        </div>

        <div ref={el=>{panelRefs.current.payments=el;}} role="tabpanel"
          id="panel-payments" aria-labelledby="tab-payments" hidden={activeTab !== 'payments'}>
          <PaymentsTab active={activeTab === 'payments'} />
        </div>

        <div ref={el=>{panelRefs.current.notices=el;}} role="tabpanel"
          id="panel-notices" aria-labelledby="tab-notices" hidden={activeTab !== 'notices'}>
          {activeTab === 'notices' && <NoticesTab />}
        </div>

        <div
          ref={(el) => {
            panelRefs.current.players = el;
          }}
          role="tabpanel"
          id="panel-players"
          aria-labelledby="tab-players"
          hidden={activeTab !== 'players'}
        >
          <PlayersTab active={activeTab === 'players'} />
        </div>

        <div
          ref={(el) => {
            panelRefs.current.stats = el;
          }}
          role="tabpanel"
          id="panel-stats"
          aria-labelledby="tab-stats"
          hidden={activeTab !== 'stats'}
        >
          <AircraftManagementTab active={activeTab === 'stats'} />
        </div>

        <div ref={el => { panelRefs.current.rockets = el; }} role="tabpanel"
          id="panel-rockets" aria-labelledby="tab-rockets" hidden={activeTab !== 'rockets'}>
          <RocketManagementTab active={activeTab === 'rockets'} />
        </div>

        <div
          ref={(el) => {
            panelRefs.current.history = el;
          }}
          role="tabpanel"
          id="panel-history"
          aria-labelledby="tab-history"
          hidden={activeTab !== 'history'}
        >
          <HistoryAuditTab active={activeTab === 'history'} />
        </div>
      </main>
    </div>
  );
}
