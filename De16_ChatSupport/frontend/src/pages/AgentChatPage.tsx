import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ApiError, api } from '../api/client';
import type { Conversation } from '../api/types';
import { ChatWindow } from '../components/ChatWindow';
import { useToast } from '../components/Toast';
import { ConfirmDialog, Spinner, StatusBadge } from '../components/ui';
import { useConversationMessages } from '../realtime/useConversationMessages';
import { fmtDateTime } from '../util';
import { useAgent } from './AgentLayout';

export default function AgentChatPage() {
  const { id = '' } = useParams();
  const { session, hub } = useAgent();
  const toast = useToast();
  const [conv, setConv] = useState<Conversation | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirm, setConfirm] = useState(false);

  useEffect(() => {
    setConv(null);
    setError(null);
    api.getConversation(session.token, id).then(setConv).catch((e) => setError(e instanceof Error ? e.message : 'Không tải được phiên.'));
  }, [id, session.token]);

  useEffect(
    () =>
      hub.subscribe({
        onConversationUpdated: (c) => { if (c.id === id) setConv(c); },
        onConversationClosed: (c) => {
          if (c.id === id) { setConv(c); toast.info('Phiên đã kết thúc.'); }
        },
        onReconnected: () => { api.getConversation(session.token, id).then(setConv).catch(() => undefined); }
      }),
    [hub.subscribe, id, session.token, toast] // eslint-disable-line react-hooks/exhaustive-deps
  );

  const mine = conv?.agentId === session.agent.id;
  const canChat = conv?.status === 'Active' && mine;
  const { messages, loading, reload } = useConversationMessages(hub, session.token, id, !!canChat);

  // Phiên chưa phải của mình (Waiting) hoặc của người khác: chỉ xem, nên tải lại định kỳ.
  useEffect(() => {
    if (!conv || canChat || conv.status === 'Closed') return;
    const t = window.setInterval(() => { reload().catch(() => undefined); }, 5000);
    return () => window.clearInterval(t);
  }, [conv, canChat, reload]);

  const accept = async () => {
    setBusy(true);
    try {
      setConv(await api.accept(session.token, id));
      toast.success('Bạn đã tiếp nhận phiên hỗ trợ.');
    } catch (e) {
      toast.error(e instanceof ApiError ? e.message : 'Không tiếp nhận được phiên.');
      api.getConversation(session.token, id).then(setConv).catch(() => undefined);
    } finally {
      setBusy(false);
    }
  };

  const close = async () => {
    setBusy(true);
    try {
      setConv(await api.close(session.token, id));
      setConfirm(false);
      toast.success('Đã đóng phiên hỗ trợ.');
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Không đóng được phiên.');
    } finally {
      setBusy(false);
    }
  };

  if (error) return <div className="page"><Link to="/agent">← Quay lại</Link><p className="field-error">{error}</p></div>;
  if (!conv) return <Spinner />;

  const blocked =
    conv.status === 'Closed' ? 'Phiên đã kết thúc. Lịch sử được giữ nguyên để tra cứu.'
    : conv.status === 'Waiting' ? 'Hãy tiếp nhận phiên để bắt đầu trả lời khách hàng.'
    : !mine ? `Phiên do ${conv.agentName} phụ trách.`
    : 'Mất kết nối. Đang kết nối lại…';

  return (
    <div className="page workspace">
      <div className="workspace-main card chat-card">
        <div className="chat-head">
          <div>
            <Link to="/agent" className="back">← Tổng quan</Link>
            <h2>{conv.topic}</h2>
            <StatusBadge status={conv.status} />
          </div>
          <div className="head-actions">
            {conv.status === 'Waiting' && (
              <button className="btn btn-primary" disabled={busy} onClick={() => void accept()}>Tiếp nhận</button>
            )}
            {conv.status !== 'Closed' && (mine || conv.status === 'Waiting') && (
              <button className="btn btn-ghost" disabled={busy} onClick={() => setConfirm(true)}>Đóng phiên</button>
            )}
          </div>
        </div>
        {loading ? <Spinner /> : (
          <ChatWindow
            messages={messages}
            selfId={session.agent.id}
            canSend={!!canChat && hub.state === 'connected'}
            blockedText={blocked}
            emptyText="Chưa có tin nhắn nào trong phiên này."
            onSend={async (content, mid) => { await hub.send(id, content, mid); }}
          />
        )}
      </div>

      <aside className="workspace-side card">
        <h3>Thông tin khách hàng</h3>
        <dl>
          <dt>Họ và tên</dt><dd>{conv.customerName}</dd>
          <dt>Email</dt><dd>{conv.customerEmail ?? 'Không cung cấp'}</dd>
          <dt>Nội dung</dt><dd>{conv.topic}</dd>
          <dt>Tạo lúc</dt><dd>{fmtDateTime(conv.createdAt)}</dd>
          <dt>Nhân viên phụ trách</dt><dd>{conv.agentName ?? 'Chưa có'}</dd>
          <dt>Tiếp nhận lúc</dt><dd>{fmtDateTime(conv.acceptedAt)}</dd>
          {conv.closedAt && (<><dt>Kết thúc lúc</dt><dd>{fmtDateTime(conv.closedAt)}</dd></>)}
        </dl>
      </aside>

      <ConfirmDialog
        open={confirm}
        title="Đóng phiên hỗ trợ?"
        message={`Phiên với ${conv.customerName} sẽ kết thúc và không thể gửi thêm tin nhắn. Lịch sử vẫn được lưu để tra cứu.`}
        confirmText="Đóng phiên"
        busy={busy}
        onConfirm={() => void close()}
        onCancel={() => setConfirm(false)}
      />
    </div>
  );
}
