// PongServer — 2인용 헤드투헤드 서버 (컬러 콘솔/단축키/상태표시/예외보강)
// .NET Framework / Console / C# 7.3

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Timers;

namespace PongServer
{
    class Program
    {
        // ── 네트워크 ───────────────────────────────────────────────
        const int Port = 9000;
        static TcpListener _listener;
        static readonly List<Client> _clients = new List<Client>();
        static readonly object _sync = new object();

        // 카운트다운 상태
        static DateTime _countdownUntil = DateTime.MinValue;
        static int _lastAnnounced = -1;

        // ── 게임 상태 (서버 권위) ─────────────────────────────────
        static float W = 940, H = 560;
        static float fieldMargin = 32f, padH = 140f, padMargin = 42f;
        static float ballW = 28, ballH = 28;

        static float p1y, p2y;
        static int scoreP1 = 0, scoreP2 = 0;

        static float b1x, b1y, b2x, b2y;
        static float v1x = 7, v1y = 5, v2x = -7, v2y = 5;

        static float paddleSpeed = 10f;

        static RectangleF Field => new RectangleF(fieldMargin, fieldMargin, W - 2 * fieldMargin, H - 2 * fieldMargin);

        // ── 도메인 모델 ───────────────────────────────────────────
        enum Role { None, P1, P2, Spec }

        sealed class Client
        {
            public TcpClient Tcp;
            public StreamReader Sr;
            public StreamWriter Sw;
            public Role Role = Role.None;
            public volatile bool Up, Down; // 이 클라이언트의 입력
        }

        // ── 종료 동기화 ───────────────────────────────────────────
        static readonly AutoResetEvent _quitEvent = new AutoResetEvent(false);

        // ── 진입점 ────────────────────────────────────────────────
        static void Main()
        {
            PrepareConsole();
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; _quitEvent.Set(); };

            Banner();
            HelpShortcuts();

            // 초기화
            p1y = p2y = (H - padH) / 2f;
            CenterBall(ref b1x, ref b1y, ref v1x, ref v1y, toRight: true);
            CenterBall(ref b2x, ref b2y, ref v2x, ref v2y, toRight: false);

            try
            {
                _listener = new TcpListener(IPAddress.Any, Port);
                _listener.Start();
            }
            catch (Exception ex)
            {
                LogWarn($"Failed to start listener on port {Port}: {ex.Message}");
                return;
            }

            LogInfo($"Listening on TCP {Port} …");
            LogInfo("Ready. Press Q / ESC / Enter (or Ctrl+C) to quit.");

            TryBeginAccept();

            // 60fps 틱
            var timer = new System.Timers.Timer(16) { AutoReset = true, Enabled = true };
            timer.Elapsed += (s, e) => Tick();

            // 서버 가동 직후 3초 카운트다운(원치 않으면 주석)
            StartCountdown(3);

            // 키 입력 처리(별도 스레드)
            var keyThread = new Thread(ConsoleKeyLoop) { IsBackground = true };
            keyThread.Start();

            // 종료 대기
            _quitEvent.WaitOne();

            // 정리
            try { timer.Stop(); timer.Dispose(); } catch { }
            try { _listener.Stop(); } catch { }

            lock (_sync)
            {
                foreach (var c in _clients)
                {
                    try { c.Tcp.Close(); } catch { }
                }
                _clients.Clear();
            }
            LogInfo("Server terminated. Bye.");
        }

        // ── 콘솔 UI ───────────────────────────────────────────────
        static void PrepareConsole()
        {
            try
            {
                Console.Title = "PongServer – Head-to-Head";
                Console.OutputEncoding = Encoding.UTF8;
                Console.ForegroundColor = ConsoleColor.White; // 글자 가시성 보장
            }
            catch { /* ignore */ }
        }

        static void Banner()
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(@"============================================================");
            Console.WriteLine(@"=  PONG SERVER (NET/COUNT/2P)                              =");
            Console.WriteLine(@"=  Protocol: STATE/COUNT/ROLE + INPUT up=.. down=..        =");
            Console.WriteLine(@"============================================================");
            Console.ForegroundColor = old;
        }

        static void HelpShortcuts()
        {
            var old = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine(" Shortcuts:  C=Countdown(3s)   R=Reset+Countdown   S=Status   Q/ESC/Enter=Quit");
            Console.ForegroundColor = old;
            Console.WriteLine();
        }

        static void StatusLine()
        {
            int nP1 = 0, nP2 = 0, nSpec = 0;
            lock (_sync)
            {
                foreach (var c in _clients)
                {
                    if (c.Role == Role.P1) nP1++;
                    else if (c.Role == Role.P2) nP2++;
                    else if (c.Role == Role.Spec) nSpec++;
                }
            }

            var old = Console.ForegroundColor;
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write("[STATUS] ");
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write($"P1:{scoreP1:00}");
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.Write("  |  ");
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Write($"P2:{scoreP2:00}");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write("  |  ");
            Console.Write($"Clients  P1:{nP1}  P2:{nP2}  Spec:{nSpec}");
            Console.WriteLine();
            Console.ForegroundColor = old;
        }

        static void ConsoleKeyLoop()
        {
            while (true)
            {
                var key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Q || key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.Enter)
                {
                    _quitEvent.Set();
                    return;
                }
                else if (key.Key == ConsoleKey.C)
                {
                    StartCountdown(3);
                    LogCount("COUNTDOWN 3s");
                }
                else if (key.Key == ConsoleKey.R)
                {
                    scoreP1 = scoreP2 = 0;
                    CenterBall(ref b1x, ref b1y, ref v1x, ref v1y, toRight: true);
                    CenterBall(ref b2x, ref b2y, ref v2x, ref v2y, toRight: false);
                    StartCountdown(3);
                    LogInfo("Reset scores/balls and started COUNTDOWN.");
                    BroadcastState();
                }
                else if (key.Key == ConsoleKey.S)
                {
                    StatusLine();
                }
            }
        }

        // ── 네트워크 ───────────────────────────────────────────────
        static void TryBeginAccept()
        {
            try { _listener.BeginAcceptTcpClient(OnAccept, null); }
            catch (Exception ex) { LogWarn($"BeginAccept failed: {ex.Message}"); }
        }

        static void OnAccept(IAsyncResult ar)
        {
            TcpClient tcp = null;
            try
            {
                tcp = _listener.EndAcceptTcpClient(ar);
            }
            catch (ObjectDisposedException)
            {
                // listener stopped during shutdown
                return;
            }
            catch (Exception ex)
            {
                LogWarn($"EndAccept failed: {ex.Message}");
            }
            finally
            {
                // 다음 accept 이어서
                TryBeginAccept();
            }

            if (tcp == null) return;

            try
            {
                tcp.NoDelay = true;

                var ns = tcp.GetStream();
                var sr = new StreamReader(ns, Encoding.UTF8);
                var sw = new StreamWriter(ns, Encoding.UTF8) { AutoFlush = true };

                var cli = new Client { Tcp = tcp, Sr = sr, Sw = sw };

                // 역할 배정: P1 → P2 → 이후는 관전
                lock (_sync)
                {
                    bool hasP1 = _clients.Exists(c => c.Role == Role.P1);
                    bool hasP2 = _clients.Exists(c => c.Role == Role.P2);
                    if (!hasP1) cli.Role = Role.P1;
                    else if (!hasP2) cli.Role = Role.P2;
                    else cli.Role = Role.Spec;

                    _clients.Add(cli);
                }

                // ROLE 알림 + 환영
                SafeWriteLine(cli, $"ROLE {cli.Role}");
                SafeWriteLine(cli, "WELCOME");

                LogConn($"Client connected as {cli.Role}");

                // 양 플레이어가 모두 접속되면 카운트다운 재시작(원치 않으면 주석)
                bool p1Now, p2Now;
                lock (_sync)
                {
                    p1Now = _clients.Exists(c => c.Role == Role.P1);
                    p2Now = _clients.Exists(c => c.Role == Role.P2);
                }
                if (p1Now && p2Now) StartCountdown(3);

                // 입력 수신 루프
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        while (tcp.Connected)
                        {
                            string line = null;
                            try
                            {
                                line = await sr.ReadLineAsync().ConfigureAwait(false);
                                if (line == null) break;
                            }
                            catch { break; }

                            // 예: "INPUT up=1 down=0"
                            if (line.StartsWith("INPUT", StringComparison.OrdinalIgnoreCase))
                            {
                                bool up = false, down = false;
                                var parts = line.Split(' ');
                                foreach (var p in parts)
                                {
                                    if (p.StartsWith("up=")) up = p.EndsWith("1");
                                    if (p.StartsWith("down=")) down = p.EndsWith("1");
                                }
                                cli.Up = up; cli.Down = down;
                            }
                        }
                    }
                    catch { /* ignore */ }
                    finally
                    {
                        try { tcp.Close(); } catch { }
                        lock (_sync) _clients.Remove(cli);
                        LogWarn("Client disconnected.");
                    }
                });
            }
            catch (Exception ex)
            {
                try { tcp.Close(); } catch { }
                LogWarn($"Client setup failed: {ex.Message}");
            }
        }

        static void StartCountdown(int seconds = 3)
        {
            _countdownUntil = DateTime.UtcNow.AddSeconds(seconds);
            _lastAnnounced = -1;
        }

        static void Tick()
        {
            // ── 카운트다운 중이면 COUNT 방송 + 상태만 전송하고 리턴
            if (DateTime.UtcNow < _countdownUntil)
            {
                int remain = (int)Math.Ceiling((_countdownUntil - DateTime.UtcNow).TotalSeconds);
                if (remain != _lastAnnounced)
                {
                    Broadcast($"COUNT {remain}\n");
                    _lastAnnounced = remain;
                    LogCount($"COUNT {remain}");
                }
                BroadcastState();
                return;
            }

            // 입력 적용: P1, P2 각각 자기 입력으로만 이동
            bool p1Up = false, p1Down = false, p2Up = false, p2Down = false;
            lock (_sync)
            {
                foreach (var c in _clients)
                {
                    if (c.Role == Role.P1) { p1Up |= c.Up; p1Down |= c.Down; }
                    else if (c.Role == Role.P2) { p2Up |= c.Up; p2Down |= c.Down; }
                }
            }

            if (p1Up) p1y -= paddleSpeed;
            if (p1Down) p1y += paddleSpeed;
            if (p2Up) p2y -= paddleSpeed;
            if (p2Down) p2y += paddleSpeed;

            p1y = Clamp(p1y, Field.Top, Field.Bottom - padH);
            p2y = Clamp(p2y, Field.Top, Field.Bottom - padH);

            // 공 업데이트(2개)
            MoveBall(ref b1x, ref b1y, ref v1x, ref v1y);
            MoveBall(ref b2x, ref b2y, ref v2x, ref v2y);

            // 상태 브로드캐스트
            BroadcastState();
        }

        static void MoveBall(ref float x, ref float y, ref float vx, ref float vy)
        {
            x += vx; y += vy;

            // 위/아래
            if (y <= Field.Top) { y = Field.Top; vy = Math.Abs(vy); }
            if (y + ballH >= Field.Bottom) { y = Field.Bottom - ballH; vy = -Math.Abs(vy); }

            // 좌/우 골라인
            if (x <= Field.Left)
            {
                scoreP2++;
                LogScore("P2 scored!");
                CenterBall(ref x, ref y, ref vx, ref vy, toRight: true);
                StartCountdown(3); // 득점 후 재카운트
                return;
            }
            if (x + ballW >= Field.Right)
            {
                scoreP1++;
                LogScore("P1 scored!");
                CenterBall(ref x, ref y, ref vx, ref vy, toRight: false);
                StartCountdown(3);
                return;
            }

            // 패들 충돌
            var padL = new RectangleF(Field.Left + padMargin - 10f, p1y, GetPadW(), padH);
            var padR = new RectangleF(Field.Right - padMargin - GetPadW() + 10f, p2y, GetPadW(), padH);
            var ball = new RectangleF(x, y, ballW, ballH);

            if (Intersects(ball, padL) && vx < 0)
            {
                vx = Math.Abs(vx) + 0.6f; vy += HitAngleDelta(ball, padL); x = padL.Right;
            }
            if (Intersects(ball, padR) && vx > 0)
            {
                vx = -Math.Abs(vx) - 0.6f; vy += HitAngleDelta(ball, padR); x = padR.Left - ballW;
            }

            vx = Clamp(vx, -18f, 18f);
            vy = Clamp(vy, -14f, 14f);
        }

        static float GetPadW() => 22f; // 서버는 이미지 없음, 고정폭

        static void CenterBall(ref float x, ref float y, ref float vx, ref float vy, bool toRight)
        {
            x = Field.Left + (Field.Width - ballW) / 2f;
            y = Field.Top + (Field.Height - ballH) / 2f;
            int tick = Environment.TickCount;
            int sign = ((tick & 1) == 0) ? 1 : -1;
            float dy = 4 + (tick % 5), dx = 7 + ((tick / 3) % 4);
            vx = toRight ? dx : -dx; vy = sign * dy;
        }

        static void BroadcastState()
        {
            string line = string.Format(CultureInfo.InvariantCulture,
                "STATE px={0} cy={1} b1={2},{3} b2={4},{5} sp={6} sc={7}\n",
                p1y, p2y, b1x, b1y, b2x, b2y, scoreP1, scoreP2);

            byte[] buf = Encoding.UTF8.GetBytes(line);

            lock (_sync)
            {
                for (int i = _clients.Count - 1; i >= 0; i--)
                {
                    var c = _clients[i];
                    try { c.Tcp.GetStream().Write(buf, 0, buf.Length); }
                    catch { try { c.Tcp.Close(); } catch { } _clients.RemoveAt(i); }
                }
            }
        }

        static void Broadcast(string s)
        {
            byte[] buf = Encoding.UTF8.GetBytes(s);
            lock (_sync)
            {
                for (int i = _clients.Count - 1; i >= 0; i--)
                {
                    var c = _clients[i];
                    try { c.Tcp.GetStream().Write(buf, 0, buf.Length); }
                    catch { try { c.Tcp.Close(); } catch { } _clients.RemoveAt(i); }
                }
            }
        }

        static void SafeWriteLine(Client c, string s)
        {
            try { c.Sw.WriteLine(s); } catch { /* ignore */ }
        }

        // ── 유틸 ───────────────────────────────────────────────
        struct RectangleF
        {
            public float X, Y, Width, Height;
            public RectangleF(float x, float y, float w, float h) { X = x; Y = y; Width = w; Height = h; }
            public float Right => X + Width; public float Bottom => Y + Height; public float Top => Y; public float Left => X;
        }
        static bool Intersects(RectangleF a, RectangleF b) =>
            !(a.Right < b.X || b.Right < a.X || a.Bottom < b.Y || b.Bottom < a.Y);

        static float HitAngleDelta(RectangleF ball, RectangleF pad)
        {
            float bCenter = ball.Y + ball.Height / 2f;
            float pCenter = pad.Y + pad.Height / 2f;
            float norm = (bCenter - pCenter) / (pad.Height / 2f);
            return norm * 4f;
        }

        static float Clamp(float v, float lo, float hi) { if (v < lo) return lo; if (v > hi) return hi; return v; }

        // ── 로깅 헬퍼 (색상) ──────────────────────────────────────
        static readonly object _logLock = new object();

        static void LogColored(ConsoleColor fg, string tag, string msg)
        {
            lock (_logLock)
            {
                var old = Console.ForegroundColor;
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write($"[{tag}] ");
                Console.ForegroundColor = fg;
                Console.WriteLine(msg);
                Console.ForegroundColor = old;
            }
        }
        static void LogInfo(string msg) => LogColored(ConsoleColor.White, "SERVER", msg);
        static void LogWarn(string msg) => LogColored(ConsoleColor.Yellow, "WARN", msg);
        static void LogConn(string msg) => LogColored(ConsoleColor.Cyan, "CONN", msg);
        static void LogScore(string msg) => LogColored(ConsoleColor.Green, "SCORE", msg);
        static void LogCount(string msg) => LogColored(ConsoleColor.Magenta, "COUNT", msg);
    }
}
