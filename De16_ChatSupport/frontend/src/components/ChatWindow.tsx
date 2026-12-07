import { useEffect, useRef, useState } from 'react';
import type { ChatMessage } from '../api/types';
import { fmtTime, newId } from '../util';
import { useToast } from './Toast';

interface Props {
  messages: ChatMessage[];
  selfId: string;
  canSend: boolean;
  /** Lý do không gửi được, hiển thị thay cho ô nhập. */
  blockedText?: string;
  emptyText: string;
  onSend(content: string, clientMessageId: string): Promise<void>;
}

const MAX = 2000;

export function ChatWindow({ messages, selfId, canSend, blockedText, emptyText, onSend }: Props) {
  const toast = useToast();
  const [text, setText] = useState('');
  const [sending, setSending] = useState(false);
  const endRef = useRef<HTMLDivElement>(null);
  const pendingId = useRef<string | null>(null);

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
  }, [messages.length]);

  const submit = async () => {
    const content = text.trim();
    if (!content || sending) return;
    pendingId.current ??= newId(); // gửi lại sau lỗi dùng cùng Id → server chống trùng
    setSending(true);
    try {
      await onSend(content, pendingId.current);
      pendingId.current = null;
      setText('');
    } catch (e) {
      toast.error(e instanceof Error ? e.message : 'Không gửi được tin nhắn.');
    } finally {
      setSending(false);
    }
  };

  return (
    <div className="chat">
      <div className="chat-scroll" aria-live="polite">
        {messages.length === 0 && <p className="chat-empty">{emptyText}</p>}
        {messages.map((m, i) => {
          const mine = m.senderId === selfId;
          const first = i === 0 || messages[i - 1].senderId !== m.senderId;
          return (
            <div key={m.id} className={`msg ${mine ? 'msg-mine' : 'msg-theirs'} ${m.senderRole === 'agent' ? 'msg-agent' : 'msg-customer'}`}>
              {first && (
                <span className="msg-name">
                  {mine ? 'Bạn' : m.senderName}
                  {m.senderRole === 'agent' && !mine ? ' · Nhân viên' : ''}
                </span>
              )}
              <div className="bubble">
                <span className="bubble-text">{m.content}</span>
                <time dateTime={m.sentAt}>{fmtTime(m.sentAt)}</time>
              </div>
            </div>
          );
        })}
        <div ref={endRef} />
      </div>

      {canSend ? (
        <form className="composer" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
          <textarea
            value={text}
            maxLength={MAX}
            rows={2}
            placeholder="Nhập tin nhắn… (Enter để gửi, Shift+Enter xuống dòng)"
            onChange={(e) => { setText(e.target.value); pendingId.current = null; }}
            onKeyDown={(e) => {
              if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); void submit(); }
            }}
          />
          <button className="btn btn-primary" type="submit" disabled={sending || text.trim().length === 0}>
            {sending ? 'Đang gửi…' : 'Gửi'}
          </button>
        </form>
      ) : (
        <div className="composer composer-blocked">{blockedText}</div>
      )}
    </div>
  );
}
