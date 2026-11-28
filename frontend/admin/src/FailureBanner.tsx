import { ApiFailure } from './api';
import { CommandIcon } from './CommandIcon';

export function FailureBanner({ failure, onRetry, onDismiss, busy }: { failure: ApiFailure; onRetry: () => void; onDismiss: () => void; busy: boolean }) {
  return <div className="failure-banner" role="alert">
    <CommandIcon name="alert" size={20} />
    <div className="failure-copy">
      <strong>{failure.title}</strong>
      <span>{failure.message}</span>
      <small><code>{failure.method} {failure.path}</code><span>HTTP {failure.status ?? '—'} · {failure.status ? 'Phản hồi API' : 'Không nhận được phản hồi'}</span><time dateTime={failure.occurredAt}>{new Date(failure.occurredAt).toLocaleTimeString('vi-VN')}</time></small>
    </div>
    <button className="btn" type="button" onClick={onRetry} disabled={busy}><CommandIcon name="refresh" /> Thử lại ngay</button>
    <button className="btn btn-icon" type="button" aria-label="Đóng thông báo lỗi" onClick={onDismiss}><CommandIcon name="close" /></button>
  </div>;
}
