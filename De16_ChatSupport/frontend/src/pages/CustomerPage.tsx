import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, api } from '../api/client';
import { customerSession, type CustomerSession } from '../api/session';
import type { Conversation } from '../api/types';
import { ChatWindow } from '../components/ChatWindow';
import { useToast } from '../components/Toast';
import { ConfirmDialog, ConnectionBadge, Spinner, StatusBadge } from '../components/ui';
import { useChatHub, type ChatHub } from '../realtime/useChatHub';
import { useConversationMessages } from '../realtime/useConversationMessages';

export default function CustomerPage() {
  const toast = useToast();
  const [session, setSession] = useState<CustomerSession | null>(() => customerSession.get());
  const [conv, setConv] = useState<Conversation | null>(null);
  const [checking, setChecking] = useState(session !== null);
  const hub = useChatHub(session?.token ?? null);

  // Khôi phục phiên đã lưu (tải lại trang không làm mất cuộc trò chuyện).
  useEffect(() => {
    if (!session) { setChecking(false); return; }
    let cancelled = false;
    api.getConversation(session.token, session.conversationId)
      .then((c) => { if (!cancelled) setConv(c); })
      .catch(() => {
        if (cancelled) return;
        customerSession.clear();
        setSession(null);
        toast.info('Phiên trước đó không còn hiệu lực. Bạn có thể bắt đầu phiên mới.');
      })
      .finally(() => { if (!cancelled) setChecking(false); });
    return () => { cancelled = true; };
  }, [session?.conversationId]); // eslint-disable-line react-hooks/exhaustive-deps

  const reset = () => {
    customerSession.clear();
    setSession(null);
    setConv(null);
  };

  return (
    <main className="page-narrow">
      <header className="topbar">
        <Link to="/" className="brand">Hỗ trợ trực tuyến</Link>
        {session && <ConnectionBadge state={hub.state} />}
      </header>

      {!session && (
        <StartForm
          onStarted={(c, s) => {
            customerSession.set(s);
            setSession(s);
            setConv(c);
          }}
        />
      )}
      {session && (checking || !conv) && <Spinner label="Đang mở phiên hỗ trợ…" />}
      {session && conv && <CustomerChat session={session} conv={conv} setConv={setConv} hub={hub} onNewSession={reset} />}
    </main>
  );
}

function StartForm({ onStarted }: { onStarted(c: Conversation, s: CustomerSession): void }) {
  const toast = useToast();
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [topic, setTopic] = useState('');
  const [errors, setErrors] = useState<Record<string, string[]>>({});
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setErrors({});
    try {
      const res = await api.createConversation(name.trim(), email.trim(), topic.trim());
      onStarted(res.conversation, { conversationId: res.conversation.id, token: res.accessToken, expiresAt: res.expiresAt });
      toast.success('Đã tạo phiên hỗ trợ. Vui lòng chờ nhân viên tham gia.');
    } catch (err) {
      if (err instanceof ApiError && err.fieldErrors) setErrors(err.fieldErrors);
      else toast.error(err instanceof Error ? err.message : 'Không tạo được phiên hỗ trợ.');
    } finally {
      setBusy(false);
    }
  };

  const err = (k: string) => errors[k]?.[0];

  return (
    <section className="card form-card">
      <h2>Bắt đầu cuộc trò chuyện</h2>
      <p className="muted">Cho chúng tôi biết bạn là ai và cần hỗ trợ điều gì.</p>
      <form onSubmit={submit} noValidate>
        <label>
          Họ và tên
          <input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} autoFocus aria-invalid={!!err('customerName')} />
          {err('customerName') && <span className="field-error">{err('customerName')}</span>}
        </label>
        <label>
          Email (không bắt buộc)
          <input type="email" value={email} onChange={(e) => setEmail(e.target.value)} maxLength={200} aria-invalid={!!err('customerEmail')} />
          {err('customerEmail') && <span className="field-error">{err('customerEmail')}</span>}
        </label>
        <label>
          Bạn cần hỗ trợ về vấn đề gì?
          <input value={topic} onChange={(e) => setTopic(e.target.value)} maxLength={200} aria-invalid={!!err('topic')} />
          {err('topic') && <span className="field-error">{err('topic')}</span>}
        </label>
        <button className="btn btn-primary btn-block" type="submit" disabled={busy}>
          {busy ? 'Đang tạo phiên…' : 'Bắt đầu chat'}
        </button>
      </form>
    </section>
  );
}

interface ChatProps {
  session: CustomerSession;
  conv: Conversation;
  setConv(c: Conversation): void;
  hub: ChatHub;
  onNewSession(): void;
}

function CustomerChat({ session, conv, setConv, hub, onNewSession }: ChatProps) {
  const toast = useToast();
  const { messages, loading } = useConversationMessages(hub, session.token, conv.id, true);
  const [confirm, setConfirm] = useState(false);
  const [closing, setClosing] = useState(false);
  const lastStatus = useRef(conv.status);

  useEffect(
    () =>
      hub.subscribe({
        onConversationUpdated: (c) => {
          if (c.id !== conv.id) return;
          if (lastStatus.current === 'Waiting' && c.status === 'Active') toast.success(`${c.agentName ?? 'Nhân viên'} đã tham gia hỗ trợ bạn.`);
          lastStatus.current = c.status;
          setConv(c);
        },
        onConversationClosed: (c) => {
          if (c.id !== conv.id) return;
          lastStatus.current = c.status;
          setConv(c);
          toast.info('Phiên hỗ trợ đã kết thúc.');
        },
        onReconnected: () => {
          api.getConversation(session.token, conv.id).then(setConv).catch(() => undefined);
        }
      }),
    [hub.subscribe, conv.id, session.token, setConv, toast] // eslint-disable-line react-hooks/exhaustive-deps
  );

  const closeConversation = async () => {
    setClosing(true);
    try {
      setConv(await api.close(session.token, conv.id));
      setConfirm(false);
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Không kết thúc được phiên.');
    } finally {
      setClosing(false);
    }
  };

  const closed = conv.status === 'Closed';
  const canSend = !closed && hub.state === 'connected';
  const blocked = closed
    ? 'Phiên hỗ trợ đã kết thúc. Bạn không thể gửi thêm tin nhắn.'
    : 'Mất kết nối. Đang kết nối lại — tin nhắn sẽ gửi được khi kết nối trở lại.';

  return (
    <section className="card chat-card">
      <div className="chat-head">
        <div>
          <h2>{conv.topic}</h2>
          <StatusBadge status={conv.status} />
        </div>
        {!closed && (
          <button className="btn btn-ghost" onClick={() => setConfirm(true)}>Kết thúc phiên</button>
        )}
      </div>

      {conv.status === 'Waiting' && (
        <div className="notice notice-wait">
          <span className="pulse" aria-hidden="true" />
          Đang chờ nhân viên tham gia. Bạn có thể gửi trước nội dung cần hỗ trợ.
        </div>
      )}
      {conv.status === 'Active' && <div className="notice notice-ok">{conv.agentName} đang hỗ trợ bạn.</div>}
      {closed && (
        <div className="notice notice-closed">
          Phiên hỗ trợ đã kết thúc.
          <button className="btn btn-primary" onClick={onNewSession}>Bắt đầu phiên mới</button>
        </div>
      )}

      {loading ? (
        <Spinner />
      ) : (
        <ChatWindow
          messages={messages}
          selfId={conv.customerId}
          canSend={canSend}
          blockedText={blocked}
          emptyText="Hãy gửi tin nhắn đầu tiên cho nhân viên tư vấn."
          onSend={async (content, id) => { await hub.send(conv.id, content, id); }}
        />
      )}

      <ConfirmDialog
        open={confirm}
        title="Kết thúc phiên hỗ trợ?"
        message="Sau khi kết thúc, bạn sẽ không gửi thêm được tin nhắn trong phiên này."
        confirmText="Kết thúc phiên"
        busy={closing}
        onConfirm={() => void closeConversation()}
        onCancel={() => setConfirm(false)}
      />
    </section>
  );
}
