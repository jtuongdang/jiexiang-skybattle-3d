import { useEffect, useState } from 'react';
import { apiFetch } from '../api';

type Client = {playerId:string; callsign:string; email:string|null; deviceCode:string; platform:string; version:string;
  previousVersion:string|null; updateState:string; targetVersion:string|null; progressPercent:number; errorCode:string|null;
  firstSeenAtUtc:string; lastSeenAtUtc:string};
type Entry = {client:Client; updateRequired:boolean; updateAvailable:boolean; seenRecently:boolean};
const states:Record<string,string>={Idle:'Đang dùng',Checking:'Kiểm tra bản mới',Downloading:'Đang tải',Ready:'Chờ thoát để cài',Applying:'Đang cài',Updated:'Đã cập nhật',Failed:'Cập nhật lỗi',Unavailable:'Chưa hỗ trợ tự cập nhật'};
const errors:Record<string,string>={network:'Kết nối',signature:'Chữ ký / tính toàn vẹn',download:'Tải bản mới',install:'Cài / khởi động bản mới',rollback:'Đã khôi phục bản cũ',permissions:'Quyền ghi thư mục',unsupported:'Thiết bị hoặc bản cài chưa hỗ trợ'};

export function ClientVersionsPanel() {
  const [entries,setEntries]=useState<Entry[]>([]),[search,setSearch]=useState(''),[query,setQuery]=useState('');
  const [version,setVersion]=useState(''),[state,setState]=useState(''),[online,setOnline]=useState(false);
  const [page,setPage]=useState(1),[more,setMore]=useState(false),[loading,setLoading]=useState(false);
  const [refresh,setRefresh]=useState(0),[message,setMessage]=useState('');
  useEffect(()=>{
    const abort=new AbortController();let running=false;
    async function load() {
      if(running)return;running=true;setLoading(true);
      try {
        const params=new URLSearchParams({q:query,version,state,online:String(online),page:String(page)});
        const data=await apiFetch<{items:Entry[];hasMore:boolean}>('/api/admin/client-versions?'+params,{signal:abort.signal});
        if(!abort.signal.aborted){setEntries(data.items);setMore(data.hasMore);setMessage('');}
      }catch(error){if(!abort.signal.aborted)setMessage((error as Error).message);}
      finally{running=false;if(!abort.signal.aborted)setLoading(false);}
    }
    void load();const timer=window.setInterval(()=>void load(),10000);
    return ()=>{abort.abort();window.clearInterval(timer);};
  },[query,version,state,online,page,refresh]);
  return <section className="panel client-versions"><div className="notice-heading"><div><h2>Tài khoản đang dùng phiên bản nào?</h2>
    <p className="hint">Theo từng tài khoản và thiết bị. “Gần đây” nghĩa là có báo cáo trong 2 phút; không khẳng định đang ở trong trận.</p></div>
    <button type="button" className="btn" disabled={loading} onClick={()=>setRefresh(v=>v+1)}>Làm mới</button></div>
    <div className="client-filters">
      <input aria-label="Tìm tài khoản hoặc thiết bị" placeholder="Tên phi công, email, mã tài khoản…" value={search} onChange={e=>setSearch(e.target.value)}/>
      <button type="button" className="btn" onClick={()=>{setPage(1);setQuery(search);}}>Tìm</button>
      <input aria-label="Lọc phiên bản" placeholder="Phiên bản chính xác" value={version} onChange={e=>{setPage(1);setVersion(e.target.value);}}/>
      <select aria-label="Trạng thái cập nhật" value={state} onChange={e=>{setPage(1);setState(e.target.value);}}><option value="">Tất cả trạng thái</option>{Object.entries(states).map(([key,label])=><option value={key} key={key}>{label}</option>)}</select>
      <label className="notice-check"><input type="checkbox" checked={online} onChange={e=>{setPage(1);setOnline(e.target.checked);}}/> Có báo cáo gần đây</label>
    </div>
    {message&&<p role="status">{message}</p>}
    <div className="table-scroll"><table><thead><tr><th>Tài khoản</th><th>Thiết bị</th><th>Phiên bản</th><th>Cập nhật</th><th>Lần báo gần nhất</th></tr></thead>
      <tbody>{entries.map(({client,seenRecently,updateRequired,updateAvailable})=><tr key={client.playerId+client.deviceCode}>
        <td><strong>{client.callsign||'Chưa đặt tên'}</strong><br/>{client.email??client.playerId}</td>
        <td>{client.platform}<br/><small title={client.deviceCode}>{client.deviceCode.slice(0,12)}…</small></td>
        <td><strong>{client.version==='unknown'?'Chưa báo phiên bản':client.version}</strong><br/>
          <small>{updateRequired?'Cần cập nhật để chơi online':updateAvailable?'Có bản mới':client.version==='unknown'?'Bản cũ chưa gửi thông tin':'Được hỗ trợ'}</small>
          {client.previousVersion&&<div className="hint">Trước: {client.previousVersion}</div>}</td>
        <td>{states[client.updateState]??client.updateState}{client.updateState==='Downloading'?' · '+client.progressPercent+'%':''}
          {client.targetVersion&&<div>→ {client.targetVersion}</div>}{client.errorCode&&<small>{errors[client.errorCode]??client.errorCode}</small>}</td>
        <td><span className={'badge '+(seenRecently?'badge-live':'badge-stale')}>{seenRecently?'Gần đây':'Chưa có báo cáo mới'}</span><br/>{new Date(client.lastSeenAtUtc).toLocaleString('vi-VN')}</td>
      </tr>)}</tbody></table></div>
    {!entries.length&&<p className="hint">Chưa có dữ liệu phù hợp. Thiết bị chưa gửi phiên bản được đánh dấu “Chưa báo phiên bản”.</p>}
    <div className="notice-heading"><button type="button" className="btn" disabled={page===1||loading} onClick={()=>setPage(p=>p-1)}>Trang trước</button><span>Trang {page} · {entries.length} thiết bị</span><button type="button" className="btn" disabled={!more||loading} onClick={()=>setPage(p=>p+1)}>Trang tiếp</button></div>
    <p className="hint">Phiên bản và tiến trình là dữ liệu client báo qua phiên đăng nhập đã xác thực; không phải bằng chứng chống giả mạo bộ cài.</p>
  </section>;
}
