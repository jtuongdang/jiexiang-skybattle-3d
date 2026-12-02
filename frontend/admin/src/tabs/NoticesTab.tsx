import { useEffect, useState } from 'react';
import { apiFetch } from '../api';
import './notices.css';
import { ClientVersionsPanel } from './ClientVersionsPanel';

type Notice = { id: string; revision: number; kind: 'Info'|'Update'|'Maintenance'; title: string; body: string;
  enabled: boolean; popup: boolean; blockNewJoins: boolean; priority: number; startsAtUtc: string|null; endsAtUtc: string|null };
type Settings = { revision: number; notices: Notice[]; release: { enabled: boolean; latestVersion: string;
  minimumOnlineVersion: string; downloadUrl: string; notes: string; autoUpdateEnabled:boolean; manifestUrl:string }; updatedBy: string; updatedAtUtc: string };
const labels = {Info:'Thông báo chung',Update:'Bản cập nhật',Maintenance:'Bảo trì'};
function localTime(value: string|null) {
  if (!value) return '';
  const date = new Date(value);
  return new Date(date.getTime()-date.getTimezoneOffset()*60000).toISOString().slice(0,16);
}
function utc(value: string) { return value ? new Date(value).toISOString() : null; }
function state(notice: Notice) {
  if (!notice.enabled) return 'Đang tắt';
  const now = Date.now();
  if (notice.endsAtUtc && Date.parse(notice.endsAtUtc)<=now) return 'Đã kết thúc';
  if (notice.startsAtUtc && Date.parse(notice.startsAtUtc)>now) return 'Đã hẹn giờ';
  return notice.blockNewJoins ? 'Đang chặn vào trận mới' : 'Đang hiển thị';
}

export function NoticesTab() {
  const [settings,setSettings] = useState<Settings|null>(null);
  const [selected,setSelected] = useState('');
  const [busy,setBusy] = useState(false);
  const [message,setMessage] = useState('');
  const [dirty,setDirty] = useState(false);
  useEffect(()=>{
    const abort=new AbortController();
    apiFetch<Settings>('/api/admin/notices',{signal:abort.signal}).then(data=>{
      setSettings(data); setSelected(data.notices[0]?.id??'');
    }).catch(error=>{if(!abort.signal.aborted) setMessage(error.message);});
    return ()=>abort.abort();
  },[]);
  async function reload() {
    setBusy(true);
    try { const data=await apiFetch<Settings>('/api/admin/notices'); setSettings(data);
      setSelected(data.notices[0]?.id??''); setDirty(false); setMessage('Đã tải cấu hình đang công bố.'); }
    catch(error) {setMessage((error as Error).message);} finally {setBusy(false);}
  }
  async function publish(event: React.FormEvent) {
    event.preventDefault(); if(!settings||busy) return;
    setBusy(true);
    try {
      const data=await apiFetch<Settings>('/api/admin/notices',{method:'PUT',headers:{'X-SkyBattle-Notice':'1'},body:JSON.stringify(settings)});
      setSettings(data); setDirty(false); setMessage('Đã công bố. Game nhận thông báo trong khoảng 30–35 giây; lịch chặn do máy chủ áp dụng.');
    } catch(error) {setMessage((error as Error).message);} finally {setBusy(false);}
  }
  function edit(id: string,patch: Partial<Notice>) {
    setSettings(old=>old?{...old,notices:old.notices.map(notice=>notice.id===id?{...notice,...patch}:notice)}:old); setDirty(true);
  }
  function release(patch: Partial<Settings['release']>) {
    setSettings(old=>old?{...old,release:{...old.release,...patch}}:old); setDirty(true);
  }
  function add(kind: Notice['kind']) {
    if(!settings||settings.notices.length>=20) return;
    const notice: Notice={id:crypto.randomUUID(),revision:0,kind,title:kind==='Maintenance'?'Bảo trì hệ thống':kind==='Update'?'Phiên bản mới đã sẵn sàng':'Thông báo mới',
      body:kind==='Maintenance'?'Hệ thống sẽ tạm ngừng nhận trận mới để cập nhật. Cảm ơn bạn đã chờ đợi.':'',
      enabled:false,popup:true,blockNewJoins:kind==='Maintenance',priority:kind==='Maintenance'?90:50,
      startsAtUtc:kind==='Maintenance'?new Date(Date.now()+15*60000).toISOString():null,
      endsAtUtc:kind==='Maintenance'?new Date(Date.now()+45*60000).toISOString():null};
    setSettings({...settings,notices:[notice,...settings.notices]}); setSelected(notice.id); setDirty(true);
  }
  if(!settings) return <section className="panel"><h2>Thông báo & Phiên bản</h2><p role="status">{message||'Đang tải cấu hình…'}</p><button className="btn" onClick={()=>void reload()}>Tải lại</button></section>;
  const notice=settings.notices.find(item=>item.id===selected);
  return <><ClientVersionsPanel /><form className="notice-admin" onSubmit={event=>void publish(event)}>
    <header className="notice-heading"><div><h2>Thông báo & Phiên bản</h2><p className="hint">Thông báo trong game, hẹn giờ bảo trì và kiểm soát bản được chơi online.</p></div>
      <button type="button" className="btn" disabled={busy} onClick={()=>void reload()}>{dirty?'Bỏ thay đổi · Tải lại':'Tải lại'}</button></header>
    {message&&<p className="notice-feedback" role="status">{message}</p>}
    <fieldset className="panel" disabled={busy}><legend>Phiên bản phát hành</legend>
      <label className="notice-check"><input type="checkbox" checked={settings.release.enabled} onChange={e=>release({enabled:e.target.checked})}/> Bật thông báo phiên bản từ Admin</label>
      <label className="notice-check"><input type="checkbox" checked={settings.release.autoUpdateEnabled??false} onChange={e=>release({autoUpdateEnabled:e.target.checked})}/> Tự tải bản desktop đã ký và cài sau khi người chơi thoát</label>
      <div className="notice-fields">
        <label>Bản mới nhất<input maxLength={100} placeholder="1.1.0-rc.18" value={settings.release.latestVersion} onChange={e=>release({latestVersion:e.target.value})}/></label>
        <label>Bản tối thiểu để chơi online<input maxLength={100} placeholder="Để trống nếu chỉ nhắc cập nhật" value={settings.release.minimumOnlineVersion} onChange={e=>release({minimumOnlineVersion:e.target.value})}/></label>
        <label className="notice-wide">Trang tải chính thức<input type="url" maxLength={500} required value={settings.release.downloadUrl} onChange={e=>release({downloadUrl:e.target.value})}/></label>
        <label className="notice-wide">Manifest tự cập nhật đã ký<input type="url" maxLength={500} required={settings.release.autoUpdateEnabled} placeholder="https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.18/SkyBattle3D-1.1.0-rc.18.update.json" value={settings.release.manifestUrl??''} onChange={e=>release({manifestUrl:e.target.value})}/></label>
        <label className="notice-wide">Nội dung cập nhật<textarea maxLength={2000} rows={4} value={settings.release.notes} onChange={e=>release({notes:e.target.value})}/></label>
      </div>
      <p className="hint">Công bố ZIP và manifest do công cụ đóng gói ký trước khi bật. API xác minh chữ ký manifest khi lưu. Tự cài áp dụng cho bộ cài desktop hỗ trợ updater và có quyền ghi; thiết bị khác dùng trang tải chính thức. Chỉ nâng bản tối thiểu sau khi bộ cài đã hoạt động.</p>
    </fieldset>
    <div className="notice-workspace"><section className="panel notice-list"><h3>Thông báo ({settings.notices.length}/20)</h3>
      <div className="notice-create">{(['Info','Update','Maintenance'] as const).map(kind=><button type="button" className="btn" disabled={busy||settings.notices.length>=20} key={kind} onClick={()=>add(kind)}>+ {labels[kind]}</button>)}</div>
      {settings.notices.map(item=><button type="button" className={'notice-item '+(selected===item.id?'selected':'')} key={item.id} onClick={()=>setSelected(item.id)}>
        <span>{labels[item.kind]} · {state(item)}</span><strong>{item.title||'Chưa có tiêu đề'}</strong><small>Ưu tiên {item.priority} · Rev {item.revision}</small></button>)}
      {!settings.notices.length&&<p className="hint">Tạo thông báo đầu tiên. Chỉ nội dung được bật và lưu mới đến người chơi.</p>}
    </section><fieldset className="panel" disabled={busy}><legend>{notice?'Nội dung thông báo':'Chọn hoặc tạo thông báo'}</legend>
      {notice&&<>
        <div className="notice-fields"><label>Loại<select value={notice.kind} onChange={e=>{const kind=e.target.value as Notice['kind']; edit(notice.id,{kind,blockNewJoins:kind==='Maintenance'&&notice.blockNewJoins});}}>
          {Object.entries(labels).map(([key,label])=><option value={key} key={key}>{label}</option>)}</select></label>
          <label>Độ ưu tiên (0–100)<input type="number" min={0} max={100} required value={notice.priority} onChange={e=>edit(notice.id,{priority:Number(e.target.value)})}/></label>
          <label className="notice-wide">Tiêu đề<input required maxLength={100} value={notice.title} onChange={e=>edit(notice.id,{title:e.target.value})}/></label>
          <label className="notice-wide">Nội dung<textarea required rows={7} maxLength={2000} value={notice.body} onChange={e=>edit(notice.id,{body:e.target.value})}/></label>
          <label>Bắt đầu · giờ máy của bạn<input type="datetime-local" value={localTime(notice.startsAtUtc)} onChange={e=>edit(notice.id,{startsAtUtc:utc(e.target.value)})}/></label>
          <label>Kết thúc · giờ máy của bạn<input type="datetime-local" value={localTime(notice.endsAtUtc)} onChange={e=>edit(notice.id,{endsAtUtc:utc(e.target.value)})}/></label>
        </div>
        <label className="notice-check"><input type="checkbox" checked={notice.enabled} onChange={e=>edit(notice.id,{enabled:e.target.checked})}/> Bật thông báo</label>
        <label className="notice-check"><input type="checkbox" checked={notice.popup} onChange={e=>edit(notice.id,{popup:e.target.checked})}/> Tự bật hộp thông báo tại sảnh (một lần cho mỗi lần sửa nội dung)</label>
        {notice.kind==='Maintenance'&&<label className="notice-check"><input type="checkbox" checked={notice.blockNewJoins} onChange={e=>edit(notice.id,{blockNewJoins:e.target.checked})}/> Chặn vào trận mới trong khoảng bảo trì</label>}
        <p className="hint">Bỏ trống giờ bắt đầu để áp dụng ngay; bỏ trống kết thúc để tiếp tục đến khi Admin tắt. Bảo trì có lịch được báo trước tối đa 24 giờ. Trận đang chạy tiếp tục; không tự ngắt người chơi.</p>
        <aside className="notice-preview"><small>XEM TRƯỚC · {state(notice)}</small><h3>{notice.title}</h3><p>{notice.body||'Nội dung sẽ xuất hiện ở đây.'}</p></aside>
        <button type="button" className="btn" onClick={()=>{setSettings({...settings,notices:settings.notices.filter(item=>item.id!==notice.id)});setSelected('');setDirty(true);}}>Xóa khỏi bản nháp</button>
      </>}
    </fieldset></div>
    <footer className="panel notice-publish"><span>{dirty?'Có thay đổi chưa công bố':'Đã đồng bộ'} · Rev {settings.revision} · {settings.updatedBy}</span>
      <button type="submit" className="btn btn-primary" disabled={busy||!dirty}>{busy?'Đang lưu…':'Lưu & Công bố'}</button></footer>
  </form></>;
}
