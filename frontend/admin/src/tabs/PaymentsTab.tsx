import { useEffect, useRef, useState } from 'react';
import { apiFetch, getSavedAdminToken } from '../api';
import './payments.css';

type Pack = { id: string; name: string; amountVnd: number; diamonds: number; bonusDiamonds: number; enabled: boolean };
type Payee = { bankBin: string; bankName: string; accountNumber: string; accountName: string };
type Configuration = { enabled: boolean; revision: number; payee: Payee; packs: Pack[] };
type Settings = { configuration: Configuration; security: { mfaEnabled: boolean; mfaRequired: boolean; emailConfigured: boolean } };
type Order = { details: { orderId: string; callsign: string; playerId: string; transferCode: string; pack: Pack; payee: Payee;
  createdAtUtc: string; expiresAtUtc: string }; status: string; unreadMessages: number; supportSuggested: boolean;
  reportedAtUtc: string | null; approvedAtUtc: string | null; receiptId: string | null; emailStatus: string;
  emailAttempts: number; emailSentAtUtc: string | null; reviewReason: string | null; bankReference: string | null };
type Thread = { order: Order; messages: { id: string; role: string; text: string; createdAtUtc: string }[] };
const root = '/api/admin/payments';
function mergeOrders(previous: Order[], incoming: Order[]) {
  const entries=new Map(previous.map(order=>[order.details.orderId,order]));
  incoming.forEach(order=>entries.set(order.details.orderId,order));
  return [...entries.values()].sort((a,b)=>b.details.createdAtUtc.localeCompare(a.details.createdAtUtc) ||
    b.details.orderId.localeCompare(a.details.orderId));
}
const labels: Record<string,string> = { Pending:'Chờ chuyển tiền', Reported:'Chờ đối chiếu', Expired:'Quá hạn chuyển',
  Approved:'Đã cộng kim cương', Rejected:'Đã từ chối', PendingEmail:'Chờ gửi' };
const stamp = (value: string | null) => value ? new Date(value).toLocaleString('vi-VN') : '—';
const emailLabels: Record<string,string> = {Pending:'Chờ gửi',Sending:'Đang gửi',Sent:'Đã gửi',Failed:'Gửi lỗi',Unavailable:'Tài khoản chưa có email đã xác minh'};
const money = (value: number) => value.toLocaleString('vi-VN') + ' đ';
const initialPacks: Pack[] = [
  {id:'pack_60',name:'Khởi đầu',amountVnd:19000,diamonds:60,bonusDiamonds:6,enabled:true},
  {id:'pack_300',name:'Gói 300',amountVnd:79000,diamonds:300,bonusDiamonds:45,enabled:true},
  {id:'pack_980',name:'Gói 980',amountVnd:249000,diamonds:980,bonusDiamonds:180,enabled:true},
  {id:'pack_1980',name:'Gói 1980',amountVnd:499000,diamonds:1980,bonusDiamonds:420,enabled:true},
  {id:'pack_3280',name:'Gói 3280',amountVnd:799000,diamonds:3280,bonusDiamonds:800,enabled:true},
  {id:'pack_6480',name:'Gói 6480',amountVnd:1499000,diamonds:6480,bonusDiamonds:1800,enabled:true}
];
function mutate<T>(path: string, body: unknown, method = 'POST') {
  return apiFetch<T>(root + path, { method, headers: {'X-SkyBattle-Payment':'1'}, body: JSON.stringify(body) });
}

export function PaymentsTab({ active }: { active: boolean }) {
  const [settings, setSettings] = useState<Settings | null>(null);
  const [configuration, setConfiguration] = useState<Configuration | null>(null);
  const [orders, setOrders] = useState<Order[]>([]);
  const [hasMore, setHasMore] = useState(true);
  const [selected, setSelected] = useState('');
  const [thread, setThread] = useState<Thread | null>(null);
  const [filter, setFilter] = useState('');
  const [password, setPassword] = useState('');
  const [totp, setTotp] = useState('');
  const [secret, setSecret] = useState('');
  const [reply, setReply] = useState('');
  const [reference, setReference] = useState('');
  const [amount, setAmount] = useState('');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const generation = useRef(0);
  const messageKey = useRef(crypto.randomUUID());

  useEffect(() => {
    if (!active) return;
    const abort = new AbortController();
    apiFetch<Settings>(root + '/settings', { signal:abort.signal }).then(data => {
      setSettings(data);
      setConfiguration(previous => previous ?? {...data.configuration,
        packs:data.configuration.packs.length ? data.configuration.packs : initialPacks});
    }).catch(error => { if (!abort.signal.aborted) setNotice(error.message); });
    return () => abort.abort();
  }, [active]);

  useEffect(() => {
    if (!active) return;
    const abort = new AbortController();
    let running = false;
    async function refresh() {
      if (running) return;
      running = true;
      try {
        const all = await apiFetch<Order[]>(root + '/orders', {signal:abort.signal});
        if (!abort.signal.aborted) setOrders(previous=>mergeOrders(previous,all));
      } catch (error) { if (!abort.signal.aborted) setNotice((error as Error).message); }
      finally { running=false; }
    }
    void refresh();
    const timer = window.setInterval(() => void refresh(), 7000);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [active]);

  useEffect(() => {
    messageKey.current=crypto.randomUUID();
    setThread(null); setReference(''); setAmount(''); setReason(''); setReply('');
    if (!active || !selected) return;
    const abort = new AbortController();
    const revision = ++generation.current;
    let running = false;
    async function refresh() {
      if (running) return;
      running = true;
      try {
        const next = await apiFetch<Thread>(root + '/orders/' + selected, {signal:abort.signal});
        if (!abort.signal.aborted && generation.current === revision) setThread(next);
      } catch (error) { if (!abort.signal.aborted) setNotice((error as Error).message); }
      finally { running = false; }
    }
    void refresh();
    const timer=window.setInterval(() => void refresh(),4000);
    return () => { abort.abort(); window.clearInterval(timer); };
  }, [active, selected]);

  async function act(operation: () => Promise<void>) {
    setBusy(true); setNotice('');
    try { await operation(); }
    catch (error) { setNotice((error as Error).message); }
    finally { setBusy(false); }
  }

  async function review(decision: 'Approve' | 'Reject') {
    if (!thread) return;
    const id=thread.order.details.orderId;
    const result=await mutate<Order>('/orders/'+id+'/review',
      {decision,amountVnd:Number(amount),bankReference:reference,reason,password,totpCode:totp});
    setPassword(''); setTotp('');
    setThread(previous=>previous?.order.details.orderId===id ? {...previous,order:result}:previous);
    setOrders(previous=>previous.map(order=>order.details.orderId===id?result:order));
    setNotice(decision==='Approve'?'Đã xác nhận và cộng kim cương. Biên nhận đã được xếp hàng gửi email.':'Đã ghi nhận từ chối.');
  }

  async function receipt(id: string) {
    const token=getSavedAdminToken();
    const response=await fetch(root+'/orders/'+id+'/receipt',{credentials:'same-origin',
      headers:token?{Authorization:'Bearer '+token}:{},signal:AbortSignal.timeout(12000)});
    if (!response.ok) throw new Error('Chưa tải được biên nhận.');
    const url=URL.createObjectURL(await response.blob());
    const anchor=document.createElement('a'); anchor.href=url; anchor.download='RC-'+id+'.pdf'; anchor.click();
    window.setTimeout(()=>URL.revokeObjectURL(url),10000);
  }

  if (!active) return null;
  const order=thread?.order;
  const patchPayee=(key: keyof Payee,value:string) => setConfiguration(old=>old&&({...old,payee:{...old.payee,[key]:value}}));
  return <section className="card payments">
    <h2>Đơn nạp & Hỗ trợ</h2>
    <p>Đối chiếu tiền thực nhận trong ngân hàng trước khi duyệt. Đơn báo đã chuyển quá 10 phút được đánh dấu cần hỗ trợ.</p>
    {notice && <p role="status" className="notice">{notice}</p>}
    <details>
      <summary>Cấu hình nhận tiền và bảo vệ thao tác</summary>
      {configuration && <div className="payment-settings">
        <label><input type="checkbox" checked={configuration.enabled} onChange={e=>setConfiguration({...configuration,enabled:e.target.checked})}/> Mở nhận đơn nạp</label>
        <div className="payments-fields">
          <label>BIN ngân hàng<input value={configuration.payee.bankBin} onChange={e=>patchPayee('bankBin',e.target.value)}/></label>
          <label>Tên ngân hàng<input value={configuration.payee.bankName} onChange={e=>patchPayee('bankName',e.target.value)}/></label>
          <label>Số tài khoản<input value={configuration.payee.accountNumber} onChange={e=>patchPayee('accountNumber',e.target.value)}/></label>
          <label>Chủ tài khoản<input value={configuration.payee.accountName} onChange={e=>patchPayee('accountName',e.target.value)}/></label>
        </div>
        <table><thead><tr><th>Gói</th><th>Giá VNĐ</th><th>Kim cương</th><th>Thưởng</th><th>Mở bán</th></tr></thead>
          <tbody>{configuration.packs.map((pack,index)=><tr key={pack.id}>
            <td><input aria-label={'Tên '+pack.id} value={pack.name} onChange={e=>setConfiguration({...configuration,packs:configuration.packs.map((p,i)=>i===index?{...p,name:e.target.value}:p)})}/></td>
            {(['amountVnd','diamonds','bonusDiamonds'] as const).map(field=><td key={field}><input type="number" aria-label={field+' '+pack.id} min="0" value={pack[field]} onChange={e=>setConfiguration({...configuration,packs:configuration.packs.map((p,i)=>i===index?{...p,[field]:Number(e.target.value)}:p)})}/></td>)}
            <td><input aria-label={'Mở '+pack.id} type="checkbox" checked={pack.enabled} onChange={e=>setConfiguration({...configuration,packs:configuration.packs.map((p,i)=>i===index?{...p,enabled:e.target.checked}:p)})}/></td>
          </tr>)}</tbody></table>
        <p>Email {settings?.security.emailConfigured?'đã cấu hình':'chưa sẵn sàng; biên nhận vẫn được lưu trong đơn'} · Xác thực hai bước {settings?.security.mfaEnabled?'đã bật':'chưa bật'}</p>
        <div className="payments-fields">
          <label>Mật khẩu quản trị<input type="password" autoComplete="current-password" value={password} onChange={e=>setPassword(e.target.value)}/></label>
          <label>Mã xác thực 6 số<input inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={totp} onChange={e=>setTotp(e.target.value)}/></label>
        </div>
        <button disabled={busy} onClick={()=>void act(async()=>{
          const data=await mutate<{configuration:Configuration}>('/settings',{configuration,password,totpCode:totp},'PUT');
          setConfiguration(data.configuration);setPassword('');setTotp('');setNotice('Đã lưu cấu hình. Giá và tài khoản của đơn cũ được giữ theo thời điểm tạo đơn.');
        })}>Lưu cấu hình</button>
        {!settings?.security.mfaEnabled && <button disabled={busy} onClick={()=>void act(async()=>{
          const data=await mutate<{secret:string}>('/mfa/enroll',{password});setSecret(data.secret);
        })}>Thiết lập ứng dụng xác thực</button>}
        {secret && <div>
          <p>Thêm tài khoản TOTP trong ứng dụng xác thực, nhập khóa dưới đây rồi điền mã 6 số để kích hoạt. Khóa hết hạn sau 5 phút.</p>
          <code>{secret}</code>
          <button disabled={busy} onClick={()=>void act(async()=>{
            await mutate('/mfa/confirm',{password,code:totp});setSecret('');setPassword('');setTotp('');
            setSettings(previous=>previous&&({...previous,security:{...previous.security,mfaEnabled:true}}));
          })}>Xác nhận bật hai bước</button>
        </div>}
      </div>}
    </details>
    <div className="payments-grid">
      <aside>
        <label>Lọc mã đơn, phi công, trạng thái<input value={filter} onChange={e=>setFilter(e.target.value)}/></label>
        <p>{orders.length} đơn đã tải</p>
        <div className="payment-order-list">{orders.filter(o=>(o.details.orderId+' '+o.details.callsign+' '+(labels[o.status]??o.status)).toLowerCase().includes(filter.toLowerCase())).map(item=><button
          key={item.details.orderId} className={selected===item.details.orderId?'selected':''} onClick={()=>setSelected(item.details.orderId)}>
          <strong>{item.details.callsign} · {money(item.details.pack.amountVnd)}</strong>
          <span>{item.details.orderId}</span>
          <span>{labels[item.status]??item.status}{item.supportSuggested?' · Quá 10 phút':''}{item.unreadMessages?' · '+item.unreadMessages+' tin mới':''}</span>
        </button>)}</div>
        {hasMore && orders.length>=100 && <button disabled={busy} onClick={()=>void act(async()=>{
          const next=await apiFetch<Order[]>(root+'/orders?before='+encodeURIComponent(orders[orders.length-1].details.orderId));
          setOrders(previous=>mergeOrders(previous,next));setHasMore(next.length===100);
        })}>Tải đơn cũ hơn</button>}
      </aside>
      <article aria-live="polite">
        {!order && <p>Chọn đơn để xem thông tin và trả lời phi công.</p>}
        {order && <>
          <h3>{order.details.orderId}</h3>
          <p>{labels[order.status]} · {order.details.callsign} · {order.details.playerId}</p>
          <p>{money(order.details.pack.amountVnd)} · {order.details.pack.diamonds} kim cương + {order.details.pack.bonusDiamonds} thưởng</p>
          <p>{order.details.payee.bankName} · {order.details.payee.accountNumber} · {order.details.payee.accountName}</p>
          <p>Nội dung chuyển khoản <strong>{order.details.transferCode}</strong></p>
          <p>Báo đã chuyển {stamp(order.reportedAtUtc)} · Xác nhận {stamp(order.approvedAtUtc)}</p>
          {order.reviewReason && <p>Kết quả đối chiếu {order.reviewReason}</p>}
          {order.status==='Approved'?<div>
            <p>Email {emailLabels[order.emailStatus]??order.emailStatus} · {order.emailAttempts} lần gửi · {stamp(order.emailSentAtUtc)}</p>
            <button disabled={busy} onClick={()=>void act(()=>receipt(order.details.orderId))}>Tải biên nhận PDF</button>
            <button disabled={busy||!['Sent','Failed'].includes(order.emailStatus)} onClick={()=>void act(async()=>{
              await mutate('/orders/'+order.details.orderId+'/resend',{});setNotice('Đã xếp hàng gửi lại email.');
            })}>Gửi lại email</button>
          </div>:order.status!=='Rejected'&&<details>
            <summary>Đối chiếu và duyệt đơn</summary>
            <div className="payments-fields">
              <label>Tiền thực nhận VNĐ<input type="number" value={amount} onChange={e=>setAmount(e.target.value)}/></label>
              <label>Mã giao dịch ngân hàng<input value={reference} onChange={e=>setReference(e.target.value)}/></label>
              <label>Nội dung đối chiếu / lý do<input value={reason} onChange={e=>setReason(e.target.value)} maxLength={450}/></label>
              <label>Mật khẩu Admin<input type="password" value={password} onChange={e=>setPassword(e.target.value)}/></label>
              <label>Mã xác thực 6 số<input maxLength={6} value={totp} onChange={e=>setTotp(e.target.value)}/></label>
            </div>
            <button disabled={busy||order.status!=='Reported'} onClick={()=>void act(()=>review('Approve'))}>Đã nhận đúng tiền · Cộng kim cương</button>
            <button disabled={busy} onClick={()=>void act(()=>review('Reject'))}>Từ chối và ghi lý do</button>
          </details>}
          <h3>Trao đổi hỗ trợ</h3>
          <div className="payment-chat" role="log">{thread?.messages.map(message=><div key={message.id} className={'message '+message.role.toLowerCase()}>
            <small>{message.role==='Admin'?'Admin':'Phi công'} · {stamp(message.createdAtUtc)}</small><p>{message.text}</p>
          </div>)}</div>
          <label>Trả lời phi công<textarea maxLength={2000} value={reply} onChange={e=>setReply(e.target.value)}/></label>
          <button disabled={busy||!reply.trim()} onClick={()=>void act(async()=>{
            const id=order.details.orderId;
            await mutate('/orders/'+id+'/messages',{text:reply,idempotencyKey:messageKey.current});
            setReply(''); messageKey.current=crypto.randomUUID();
            const next=await apiFetch<Thread>(root+'/orders/'+id);
            setThread(previous=>previous?.order.details.orderId===id?next:previous);
          })}>Gửi phản hồi</button>
        </>}
      </article>
    </div>
  </section>;
}
