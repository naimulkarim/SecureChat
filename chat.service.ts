import { Injectable, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Router } from '@angular/router';
import * as signalR from '@microsoft/signalr';
import { Observable, firstValueFrom } from 'rxjs';
import { environment } from '../../environments/environment';
import { AuthService } from '../auth/auth.service';
import { Message, Conversation, TypingIndicator } from './chat.models';

@Injectable({ providedIn: 'root' })
export class ChatService {
  private http   = inject(HttpClient);
  private auth   = inject(AuthService);
  private router = inject(Router);

  private hub!: signalR.HubConnection;

  // ── Signals ───────────────────────────────────────────────────────────────
  messages       = signal<Message[]>([]);
  conversations  = signal<Conversation[]>([]);
  typingUsers    = signal<TypingIndicator[]>([]);
  connected      = signal(false);

  unreadCount = computed(() =>
    this.conversations().reduce((sum, c) => sum + c.unreadCount, 0)
  );

  // ── Hub lifecycle ─────────────────────────────────────────────────────────

  async connect(): Promise<void> {
    this.hub = new signalR.HubConnectionBuilder()
      .withUrl(`${environment.apiUrl}/hubs/chat`, {
        // Token factory ensures hub always uses the current (possibly refreshed) token
        accessTokenFactory: () => this.auth.accessToken() ?? '',
        transport: signalR.HttpTransportType.WebSockets,
        skipNegotiation: true,
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(
        environment.production
          ? signalR.LogLevel.Error
          : signalR.LogLevel.Information
      )
      .build();

    // ── Incoming events ───────────────────────────────────────────────────
    this.hub.on('ReceiveMessage', (msg: Message) => {
      this.messages.update(msgs => [...msgs, msg]);
      this.conversations.update(convs =>
        convs.map(c =>
          c.id === msg.conversationId
            ? { ...c, lastMessage: msg, unreadCount: c.unreadCount + 1 }
            : c
        )
      );
    });

    this.hub.on('TypingIndicator', (indicator: TypingIndicator) => {
      this.typingUsers.update(users => {
        const filtered = users.filter(u =>
          !(u.userId === indicator.userId && u.conversationId === indicator.conversationId)
        );
        return indicator.isTyping ? [...filtered, indicator] : filtered;
      });
    });

    this.hub.onreconnecting(() => this.connected.set(false));
    this.hub.onreconnected(() => this.connected.set(true));
    this.hub.onclose(() => this.connected.set(false));

    await this.hub.start();
    this.connected.set(true);
  }

  async disconnect(): Promise<void> {
    await this.hub?.stop();
    this.connected.set(false);
  }

  // ── Hub methods ───────────────────────────────────────────────────────────

  sendMessage(conversationId: string, content: string): Promise<void> {
    return this.hub.invoke('SendMessage', { conversationId, content });
  }

  sendTyping(conversationId: string, isTyping: boolean): Promise<void> {
    return this.hub.invoke('SendTyping', conversationId, isTyping);
  }

  joinConversation(conversationId: string): Promise<void> {
    return this.hub.invoke('JoinConversation', conversationId);
  }

  // ── REST calls ────────────────────────────────────────────────────────────

  loadConversations(): Observable<Conversation[]> {
    return this.http.get<Conversation[]>(`${environment.apiUrl}/api/conversations`);
  }

  loadMessages(conversationId: string, page = 1): Observable<Message[]> {
    return this.http.get<Message[]>(
      `${environment.apiUrl}/api/conversations/${conversationId}/messages?page=${page}`
    );
  }

  createConversation(participantIds: string[]): Observable<Conversation> {
    return this.http.post<Conversation>(`${environment.apiUrl}/api/conversations`, {
      participantIds
    });
  }

  markRead(conversationId: string): Observable<void> {
    this.conversations.update(convs =>
      convs.map(c => c.id === conversationId ? { ...c, unreadCount: 0 } : c)
    );
    return this.http.post<void>(
      `${environment.apiUrl}/api/conversations/${conversationId}/read`, {}
    );
  }
}
