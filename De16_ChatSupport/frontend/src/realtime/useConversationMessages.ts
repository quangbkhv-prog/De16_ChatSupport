import { useCallback, useEffect, useState } from 'react';
import { api } from '../api/client';
import type { ChatMessage } from '../api/types';
import { mergeMessages } from '../util';
import type { ChatHub } from './useChatHub';

/**
 * Tải lịch sử tin nhắn của một phiên, nhận tin mới qua SignalR và (tuỳ chọn) tham gia group của phiên.
 * Sau khi kết nối lại sẽ join lại group và tải bù các tin bị lỡ.
 */
export function useConversationMessages(hub: ChatHub, token: string, conversationId: string, joinGroup: boolean) {
  const [messages, setMessages] = useState<ChatMessage[]>([]);
  const [loading, setLoading] = useState(true);
  const { subscribe, join, leave, state } = hub;

  const reload = useCallback(async () => {
    let after = 0;
    for (;;) {
      const page = await api.messages(token, conversationId, after, 500);
      setMessages((prev) => mergeMessages(prev, page.items));
      if (!page.hasMore) break;
      after = page.nextAfterSequence;
    }
  }, [token, conversationId]);

  useEffect(() => {
    setMessages([]);
    setLoading(true);
    reload().catch(() => undefined).finally(() => setLoading(false));
  }, [reload]);

  useEffect(
    () =>
      subscribe({
        onMessage: (m) => {
          if (m.conversationId === conversationId) setMessages((prev) => mergeMessages(prev, [m]));
        },
        onReconnected: () => {
          if (joinGroup) join(conversationId).catch(() => undefined);
          reload().catch(() => undefined);
        }
      }),
    [subscribe, join, conversationId, joinGroup, reload]
  );

  useEffect(() => {
    if (!joinGroup || state !== 'connected') return;
    let active = true;
    join(conversationId)
      .then(() => (active ? reload() : undefined))
      .catch(() => undefined);
    return () => {
      active = false;
      void leave(conversationId).catch(() => undefined);
    };
  }, [joinGroup, state, join, leave, conversationId, reload]);

  return { messages, loading, reload };
}
