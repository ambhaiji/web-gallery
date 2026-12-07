// Control-plane WebSocket client: request/response correlated by id, auto-reconnect.
export class WsClient {
    constructor({ onStatus }) {
        this.onStatus = onStatus;
        this.pending = new Map();
        this.nextId = 1;
        this.retryMs = 500;
        this.socket = null;
        this.connect();
    }

    connect() {
        const proto = location.protocol === 'https:' ? 'wss' : 'ws';
        const socket = new WebSocket(`${proto}://${location.host}/ws`);
        this.socket = socket;

        socket.onopen = () => {
            this.retryMs = 500;
            this.onStatus(true);
        };

        socket.onmessage = (e) => {
            let msg;
            try { msg = JSON.parse(e.data); } catch { return; }
            const entry = this.pending.get(msg.id);
            if (!entry) return;
            this.pending.delete(msg.id);
            if (msg.ok) {
                entry.resolve(msg);
            } else {
                const err = new Error(msg.error || 'Request failed');
                if (msg.cancelled) err.cancelled = true;
                entry.reject(err);
            }
        };

        socket.onclose = () => {
            this.onStatus(false);
            for (const { reject } of this.pending.values()) reject(new Error('Connection lost'));
            this.pending.clear();
            setTimeout(() => this.connect(), this.retryMs);
            this.retryMs = Math.min(this.retryMs * 2, 8000);
        };
    }

    request(op, payload = {}) {
        return new Promise((resolve, reject) => {
            if (!this.socket || this.socket.readyState !== WebSocket.OPEN) {
                reject(new Error('Not connected'));
                return;
            }
            const id = String(this.nextId++);
            this.pending.set(id, { resolve, reject });
            this.socket.send(JSON.stringify({ id, op, ...payload }));
        });
    }
}
