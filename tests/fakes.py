"""Stand-ins for Stripe, Brevo, an ntfy server and an SMTP server, for the tests only. Addresses starting with /_ are for the test itself."""
import http.server, json, re, socketserver, threading, urllib.parse

sessions, subscriptions, messages = {}, {}, []

class Web(http.server.BaseHTTPRequestHandler):
    def answer(self, value, status=200):
        data = json.dumps(value).encode()
        self.send_response(status)
        self.send_header('Content-Type', 'application/json'); self.send_header('Content-Length', str(len(data))); self.end_headers()
        self.wfile.write(data)
    def body(self): return self.rfile.read(int(self.headers.get('Content-Length') or 0)).decode()
    def do_GET(self):
        part = self.path.split('/')
        if self.path == '/_messages': return self.answer(messages)
        if self.path == '/_sessions': return self.answer(sessions)
        if part[1] == '_pay':
            s = sessions[part[2]]; s.update(status='complete', payment_status='paid')
            if s['mode'] == 'subscription':
                s['subscription'] = part[2].replace('cs_', 'sub_')
                subscriptions[s['subscription']] = {'id': s['subscription'], 'status': 'active', 'cancel_at': None}
            return self.answer(s)
        if part[1] == '_set': sessions[part[2]].update(json.loads(urllib.parse.unquote(part[3]))); return self.answer({})
        if part[1] == '_sub': subscriptions[part[2]]['status'] = part[3]; return self.answer({})
        if self.headers.get('Authorization') != 'Bearer sk_test_fake': return self.answer({'error': 'key'}, 401)
        found = sessions.get(part[-1]) if '/checkout/sessions/' in self.path else subscriptions.get(part[-1])
        self.answer(found or {'error': 'missing'}, 200 if found else 404)
    def do_POST(self):
        body = self.body()
        if self.path == '/':
            messages.append(json.loads(body)); return self.answer({})
        if self.path == '/v3/smtp/email':
            if self.headers.get('api-key') != 'brevo-fake': return self.answer({'code': 'unauthorized', 'message': 'Key not found'}, 401)
            m = json.loads(body); to = [t['email'] for t in m['to']]
            if 'owner@example.com' in to: return self.answer({'code': 'invalid_parameter', 'message': 'Sender is not verified'}, 400)
            messages.append({'mail': True, 'brevo': m, 'to': to, 'text': m['textContent']}); return self.answer({'messageId': '<1@fake>'}, 201)
        if self.headers.get('Authorization') != 'Bearer sk_test_fake': return self.answer({'error': 'key'}, 401)
        form = dict(urllib.parse.parse_qsl(body))
        if self.path == '/v1/checkout/sessions':
            id = f'cs_{len(sessions) + 1}'
            sessions[id] = {'id': id, 'mode': form['mode'], 'status': 'open', 'payment_status': 'unpaid', 'subscription': None, 'form': form,
                            'url': re.match(r'https?://[^/]+', form['success_url'])[0] + '/health?session=' + id}
            return self.answer(sessions[id])
        s = subscriptions[self.path.split('/')[-1]]
        if form.get('cancel_at_period_end') == 'true': s['cancel_at'] = 1893456000
        self.answer(s)
    def log_message(self, *a): pass

class Mail(socketserver.StreamRequestHandler):
    def handle(self):
        say = lambda t: self.wfile.write((t + '\r\n').encode())
        say('220 fake'); mail = {'mail': True, 'to': []}
        for line in self.rfile:
            line = line.decode().strip(); word = line[:4].upper()
            if word in ('EHLO', 'HELO'): say('250 fake')
            elif word == 'RCPT': mail['to'].append(line); say('250 ok')
            elif word == 'DATA':
                say('354 go'); text = []
                for l in self.rfile:
                    if l.strip() == b'.': break
                    text.append(l.decode())
                mail['text'] = ''.join(text); messages.append(mail); say('250 ok')
            elif word == 'QUIT': say('221 bye'); return
            else: say('250 ok')

threading.Thread(target=socketserver.ThreadingTCPServer(('', 25), Mail).serve_forever, daemon=True).start()
http.server.ThreadingHTTPServer(('', 80), Web).serve_forever()
