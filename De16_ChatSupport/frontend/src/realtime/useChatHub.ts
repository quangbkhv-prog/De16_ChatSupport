import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import type { ChatMessage, Conversation } from '../api/types';

export type ConnState = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

export interface HubListener {
  onMessage?(m: ChatMessage): void;
  onConversationCreated?(c: Conversation): void;
  onConversationUpdated?(c: Conversation): void;
  onConversationClosed?(c: Conversation): void;
  /** Gọi sau khi kết nối lại thành công (client tự join lại group và tải lại tin còn thiếu). */
  onReconnected?(): void;
}

export interface ChatHub {
  state: ConnState;
  subscribe(listener: HubListener): () => void;
  join(conversationId: string): Promise<Conversation>;
  leave(conversationId: string): Promise<void>;
  send(conversationId: string, content: string, clientMessageId: string): Promise<ChatMessage>;
}

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

/** Một kết nối SignalR cho cả trang; tự kết nối lại vô hạn với backoff tối đa 15 giây. */
export function useChatHub(token: string | null): ChatHub {
  const [state, setState] = useState<ConnState>('disconnected');
  const connRef = useRef<HubConnection | null>(null);
  const listeners = useRef(new Set<HubListener>());

  useEffect(() => {
    if (!token) {
      setState('disconnected');
      return;
    }

    let stopped = false;
    const conn = new HubConnectionBuilder()
      .withUrl('/hubs/chat', { accessTokenFactory: () => token })
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (ctx) => Math.min(1000 * 2 ** ctx.previousRetryCount, 15000) })
      .configureLogging(LogLevel.Warning)
      .build();
    connRef.current = conn;

    const each = (fn: (l: HubListener) => void) => listeners.current.forEach(fn);
    conn.on('ReceiveMessage', (m: ChatMessage) => each((l) => l.onMessage?.(m)));
    conn.on('ConversationCreated', (c: Conversation) => each((l) => l.onConversationCreated?.(c)));
    conn.on('ConversationUpdated', (c: Conversation) => each((l) => l.onConversationUpdated?.(c)));
    conn.on('ConversationClosed', (c: Conversation) => each((l) => l.onConversationClosed?.(c)));

    conn.onreconnecting(() => setState('reconnecting'));
    conn.onreconnected(() => {
      setState('connected');
      each((l) => l.onReconnected?.());
    });
    conn.onclose(() => {
      if (!stopped) {
        setState('disconnected');
        void startLoop();
      }
    });

    async function startLoop() {
      let attempt = 0;
      while (!stopped) {
        try {
          setState(attempt === 0 ? 'connecting' : 'reconnecting');
          await conn.start();
          if (stopped) return;
          setState('connected');
          if (attempt > 0) each((l) => l.onReconnected?.());
          return;
        } catch {
          attempt++;
          await sleep(Math.min(1000 * 2 ** Math.min(attempt, 4), 15000));
        }
      }
    }

    void startLoop();
    return () => {
      stopped = true;
      connRef.current = null;
      void conn.stop();
    };
  }, [token]);

  const subscribe = useCallback((l: HubListener) => {
    listeners.current.add(l);
    return () => { listeners.current.delete(l); };
  }, []);

  const ensure = (): HubConnection => {
    const c = connRef.current;
    if (!c || c.state !== HubConnectionState.Connected) throw new Error('Đang mất kết nối, vui lòng chờ kết nối lại.');
    return c;
  };

  const join = useCallback((id: string) => ensure().invoke<Conversation>('JoinConversation', id), []);
  const leave = useCallback(async (id: string) => {
    const c = connRef.current;
    if (c && c.state === HubConnectionState.Connected) await c.invoke('LeaveConversation', id);
  }, []);
  const send = useCallback(
    (id: string, content: string, clientMessageId: string) => ensure().invoke<ChatMessage>('SendMessage', id, content, clientMessageId),
    []
  );

  return useMemo(() => ({ state, subscribe, join, leave, send }), [state, subscribe, join, leave, send]);
}
