import { useEffect, useState } from 'react';
import { apiFetch } from '../api';
interface EmailStatus { configured: boolean; senderAddress: string; expiresInSeconds: number; resendAfterSeconds: number; maxAttempts: number }
export function EmailLoginPanel({ active }: { active: boolean }) {
  const [status, setStatus] = useState<EmailStatus | null>(null);
  useEffect(() => {
    if (!active) return;
    const abort = new AbortController();
    apiFetch<EmailStatus>('/api/admin/email-login/status', { signal: abort.signal }).then(setStatus).catch(() => {});
    return () => abort.abort();
  }, [active]);
  return <section className="card" aria-label="Đăng nhập email iPhone">
    <h3>Đăng nhập email trên iPhone</h3>
    <p role="status">{status ? status.configured ? `Sẵn sàng gửi mã từ ${status.senderAddress}` : 'Chưa cấu hình dịch vụ gửi email trên server.' : 'Đang kiểm tra dịch vụ gửi mã…'}</p>
    {status && <p className="hint">Mã 6 số · Hiệu lực {status.expiresInSeconds / 60} phút · Gửi lại sau {status.resendAfterSeconds}s · Tối đa {status.maxAttempts} lần nhập sai.</p>}
    <p className="hint">Xác nhận email tự cấp quyền thiết bị iPhone mới. Thiết bị bị từ chối hoặc thu hồi quyền vẫn bị chặn. Thông tin SMTP và mật khẩu ứng dụng được cấu hình riêng trên server.</p>
  </section>;
}
