// GameForm.cs — 상단 점수판 + 좌/우 패널 + 중앙 필드 렌더링 + NET + COUNT + 이미지 로더 UI
// Target: .NET Framework 4.7.2 / C# 7.3

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace pong
{
    public class GameForm : Form
    {
        // ======== 네트워킹 ========
        private TcpClient _cli;
        private StreamReader _sr;
        private StreamWriter _sw;
        private volatile bool _connected;
        private bool _netStarted;
        private DateTime _lastStateAt = DateTime.MinValue;
        private DateTime _kickoffUntil = DateTime.MinValue;

        // 서버 상태(수신값)
        private volatile float _sv_playerY, _sv_cpuY;
        private volatile float _sv_b1x, _sv_b1y, _sv_b2x, _sv_b2y;
        private volatile int _sv_sp, _sv_sc;

        // 마지막 전송 입력(중복 방지)
        private bool _lastUp, _lastDown;

        // ======== 이미지 경로(선택) ========
        private const string SOCCER_BALL_PATH = "";
        private const string GK_LEFT_PATH = "";
        private const string GK_RIGHT_PATH = "";
        private const string GRASS_PATH = "";

        // ======== 레이아웃/필드 ========
        private Panel _uiBar;          // 상단 컨트롤
        private Panel _scoreBar;       // 상단 점수판
        private Panel _leftPanel;      // 좌측 사이드
        private Panel _rightPanel;     // 우측 사이드

        private readonly float FieldMargin = 32f;
        private readonly float GoalDepth = 12f;
        private readonly float GoalPostWidth = 6f;

        // ======== 게임 객체 ========
        private SizeF ballSize = new SizeF(28, 28);
        private PointF p1 = new PointF(260, 220), v1 = new PointF(6, 5);
        private PointF p2 = new PointF(520, 320), v2 = new PointF(-7, 5);

        private float padH = 140f;
        private float padMargin; // 런타임 계산
        private float playerY, cpuY;
        private float paddleSpeed = 10f;
        private bool goUp, goDown;

        private int playerScore = 0, cpuScore = 0;
        private const int WinScore = 10;

        // ======== 리소스/타이머 ========
        private readonly Timer t = new Timer();
        private Image imgBall, imgGkL, imgGkR, imgGrass;

        // ======== UI 컨트롤들 ========
        private TextBox _txtHost;
        private NumericUpDown _numPort;
        private Button _btnConnect, _btnDisconnect, _btnResetLocal;
        private TrackBar _trkPadSpeed;
        private Label _lblStatus;

        // 점수판 라벨
        private Label _lblP1, _lblScoreP1, _lblCenter, _lblScoreP2, _lblP2, _lblNetSmall;

        // 이미지 로더
        private Button _btnLoadBall, _btnLoadGkL, _btnLoadGkR, _btnLoadGrass;
        private CheckBox _chkMirrorRight;
        private Label _lblImgHint;

        public GameForm()
        {
            Text = "Pong – UI Panels + Scoreboard";
            BackColor = Color.Black;
            ClientSize = new Size(1100, 700);
            DoubleBuffered = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;

            BuildTopBars();
            BuildSidePanels();

            // 초기 패들 위치(필드 계산은 Load 이후)
            playerY = 100;
            cpuY = 100;

            // 텍스처 로드
            LoadTexture(ref imgBall, SOCCER_BALL_PATH);
            LoadTexture(ref imgGkL, GK_LEFT_PATH, true);
            LoadTexture(ref imgGkR, GK_RIGHT_PATH, true);
            LoadTexture(ref imgGrass, GRASS_PATH);

            // 타이머
            t.Interval = 16; // ~60fps
            t.Tick += (s, e) =>
            {
                Step();
                UpdateScoreBarText();
                Invalidate();
            };
            t.Start();

            // 입력
            KeyDown += OnKeyDownLocal;
            KeyUp += OnKeyUpLocal;

            // 자동 연결(원치 않으면 주석)
            Shown += async (s, e) =>
            {
                if (_netStarted) return;
                _netStarted = true;
                await StartNetwork(_txtHost.Text, (int)_numPort.Value);
                UpdateStatusLabel();
                UpdateScoreBarText();
            };

            Load += (s, e) => { RecenterAll(true); };
            Resize += (s, e) => { RecenterAll(false); };
        }

        // ─────────── UI: 상단 컨트롤바 + 점수판
        private void BuildTopBars()
        {
            _uiBar = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = Color.FromArgb(28, 28, 28) };
            Controls.Add(_uiBar);

            _txtHost = new TextBox { Text = "127.0.0.1", Width = 120, Left = 8, Top = 12 };
            _uiBar.Controls.Add(_txtHost);

            _numPort = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 9000, Width = 80, Left = _txtHost.Right + 6, Top = 10 };
            _uiBar.Controls.Add(_numPort);

            _btnConnect = new Button { Text = "Connect", Left = (int)_numPort.Right + 6, Top = 8, Width = 80, Height = 28 };
            _btnConnect.Click += async (s, e) => { await StartNetwork(_txtHost.Text.Trim(), (int)_numPort.Value); UpdateStatusLabel(); UpdateScoreBarText(); };
            _uiBar.Controls.Add(_btnConnect);

            _btnDisconnect = new Button { Text = "Disconnect", Left = _btnConnect.Right + 6, Top = 8, Width = 90, Height = 28 };
            _btnDisconnect.Click += (s, e) => { try { _connected = false; _cli?.Close(); } catch { } UpdateStatusLabel(); UpdateScoreBarText(); };
            _uiBar.Controls.Add(_btnDisconnect);

            _btnResetLocal = new Button { Text = "Reset(Local)", Left = _btnDisconnect.Right + 6, Top = 8, Width = 96, Height = 28 };
            _btnResetLocal.Click += (s, e) =>
            {
                playerScore = cpuScore = 0;
                CenterBall(ref p1, ref v1, true);
                CenterBall(ref p2, ref v2, false);
                t.Start();
            };
            _uiBar.Controls.Add(_btnResetLocal);

            _trkPadSpeed = new TrackBar
            {
                Minimum = 4,
                Maximum = 20,
                Value = (int)Math.Round(paddleSpeed),
                TickFrequency = 2,
                AutoSize = false,
                Width = 140,
                Height = 28,
                Left = _btnResetLocal.Right + 10,
                Top = 10
            };
            _trkPadSpeed.Scroll += (s, e) => { paddleSpeed = _trkPadSpeed.Value; };
            _uiBar.Controls.Add(_trkPadSpeed);

            _lblStatus = new Label { AutoSize = true, ForeColor = Color.White, Left = _trkPadSpeed.Right + 10, Top = 14, Text = "NET: Disconnected" };
            _uiBar.Controls.Add(_lblStatus);

            _chkMirrorRight = new CheckBox
            {
                Text = "Mirror Right",
                ForeColor = Color.White,
                AutoSize = true,
                Left = _lblStatus.Right + 16,
                Top = 14,
                Checked = string.IsNullOrEmpty(GK_RIGHT_PATH)
            };
            _chkMirrorRight.CheckedChanged += (s, e) =>
            {
                if (_chkMirrorRight.Checked) { imgGkR?.Dispose(); imgGkR = null; }
                UpdateImgHint();
            };
            _uiBar.Controls.Add(_chkMirrorRight);

            _btnLoadGkL = new Button { Text = "GK-L", Width = 56, Height = 28, Left = _chkMirrorRight.Right + 8, Top = 8 };
            _btnLoadGkL.Click += (s, e) => { if (PickAndLoadImage(ref imgGkL, true, out _)) { UpdateImgHint(); } };
            _uiBar.Controls.Add(_btnLoadGkL);

            _btnLoadGkR = new Button { Text = "GK-R", Width = 56, Height = 28, Left = _btnLoadGkL.Right + 6, Top = 8 };
            _btnLoadGkR.Click += (s, e) =>
            {
                if (_chkMirrorRight.Checked)
                {
                    MessageBox.Show("Mirror Right 해제 후 오른쪽 이미지를 설정하세요.");
                    return;
                }
                if (PickAndLoadImage(ref imgGkR, true, out _)) { UpdateImgHint(); }
            };
            _uiBar.Controls.Add(_btnLoadGkR);

            _btnLoadBall = new Button { Text = "Ball", Width = 56, Height = 28, Left = _btnLoadGkR.Right + 6, Top = 8 };
            _btnLoadBall.Click += (s, e) => { if (PickAndLoadImage(ref imgBall, false, out _)) { UpdateImgHint(); } };
            _uiBar.Controls.Add(_btnLoadBall);

            _btnLoadGrass = new Button { Text = "Grass", Width = 64, Height = 28, Left = _btnLoadBall.Right + 6, Top = 8 };
            _btnLoadGrass.Click += (s, e) => { if (PickAndLoadImage(ref imgGrass, false, out _)) { UpdateImgHint(); } };
            _uiBar.Controls.Add(_btnLoadGrass);

            _lblImgHint = new Label { AutoSize = true, ForeColor = Color.Silver, Left = _btnLoadGrass.Right + 10, Top = 14 };
            _uiBar.Controls.Add(_lblImgHint);
            UpdateImgHint();

            // 상단 점수판
            _scoreBar = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Color.FromArgb(18, 18, 18), Padding = new Padding(12, 6, 12, 6) };
            Controls.Add(_scoreBar);
            _lblP1 = new Label { Text = "HOME", AutoSize = true, ForeColor = Color.LightGreen, Font = new Font("Segoe UI", 11, FontStyle.Bold), Dock = DockStyle.Left };
            _lblScoreP1 = new Label { Text = "00", Width = 60, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Consolas", 24, FontStyle.Bold), Dock = DockStyle.Left };
            _lblCenter = new Label { Text = "PONG – READY", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Orange, Font = new Font("Segoe UI", 14, FontStyle.Bold) };
            _lblScoreP2 = new Label { Text = "00", Width = 60, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Consolas", 24, FontStyle.Bold), Dock = DockStyle.Right };
            _lblP2 = new Label { Text = "AWAY", AutoSize = true, ForeColor = Color.LightCoral, Font = new Font("Segoe UI", 11, FontStyle.Bold), Dock = DockStyle.Right };
            _lblNetSmall = new Label { Text = "NET: Disconnected", AutoSize = true, ForeColor = Color.Silver, Font = new Font("Segoe UI", 9), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _scoreBar.Controls.AddRange(new Control[] { _lblP1, _lblScoreP1, _lblCenter, _lblScoreP2, _lblP2, _lblNetSmall });
            _scoreBar.Resize += (s, e) => { _lblNetSmall.Left = _scoreBar.Width - _lblNetSmall.Width - 12; _lblNetSmall.Top = 6; };
        }

        // ─────────── UI: 좌/우 패널
        private void BuildSidePanels()
        {
            _leftPanel = new Panel { Dock = DockStyle.Left, Width = 160, BackColor = Color.FromArgb(20, 25, 20), Padding = new Padding(8) };
            Controls.Add(_leftPanel);
            _leftPanel.BringToFront();
            _leftPanel.Controls.Add(new Label { Text = "HOME PANEL", Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 11, FontStyle.Bold) });

            _rightPanel = new Panel { Dock = DockStyle.Right, Width = 160, BackColor = Color.FromArgb(25, 20, 20), Padding = new Padding(8) };
            Controls.Add(_rightPanel);
            _rightPanel.BringToFront();
            _rightPanel.Controls.Add(new Label { Text = "AWAY PANEL", Dock = DockStyle.Top, Height = 28, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.White, Font = new Font("Segoe UI", 11, FontStyle.Bold) });
        }

        // ─────────── 입력
        private void OnKeyDownLocal(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { goUp = true; SendInput(); }
            if (e.KeyCode == Keys.Down) { goDown = true; SendInput(); }
            if (e.KeyCode == Keys.Escape) Close();

            if (e.KeyCode == Keys.Space && (playerScore >= WinScore || cpuScore >= WinScore))
            {
                playerScore = cpuScore = 0;
                CenterBall(ref p1, ref v1, true);
                CenterBall(ref p2, ref v2, false);
                t.Start();
            }
        }
        private void OnKeyUpLocal(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { goUp = false; SendInput(); }
            if (e.KeyCode == Keys.Down) { goDown = false; SendInput(); }
        }

        // ─────────── 네트워크
        private async Task StartNetwork(string host, int port)
        {
            try
            {
                _cli = new TcpClient();
                await _cli.ConnectAsync(host, port).ConfigureAwait(false);
                _cli.NoDelay = true;

                var ns = _cli.GetStream();
                _sr = new StreamReader(ns, Encoding.UTF8);
                _sw = new StreamWriter(ns, Encoding.UTF8) { AutoFlush = true };
                _connected = true;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (_connected)
                        {
                            var line = await _sr.ReadLineAsync().ConfigureAwait(false);
                            if (line == null) break;

                            if (line.StartsWith("STATE", StringComparison.OrdinalIgnoreCase))
                            {
                                ParseState(line);
                                _lastStateAt = DateTime.UtcNow;
                                BeginInvoke((Action)(() => { UpdateStatusLabel(); UpdateScoreBarText(); }));
                            }
                            else if (line.StartsWith("COUNT", StringComparison.OrdinalIgnoreCase))
                            {
                                var s = line.Substring(5).Trim();
                                if (int.TryParse(s, out var sec))
                                    _kickoffUntil = DateTime.UtcNow.AddSeconds(sec);
                                BeginInvoke((Action)(() => { UpdateStatusLabel(); UpdateScoreBarText(); }));
                            }
                        }
                    }
                    catch { /* ignore */ }
                    finally
                    {
                        _connected = false;
                        try { _cli?.Close(); } catch { }
                        BeginInvoke((Action)(() => { UpdateStatusLabel(); UpdateScoreBarText(); }));
                    }
                });
            }
            catch
            {
                _connected = false;
                try { _cli?.Close(); } catch { }
                UpdateStatusLabel();
                UpdateScoreBarText();
            }
        }

        private void ParseState(string line)
        {
            try
            {
                var p = line.Split(' ');
                float px = 0, cy = 0, b1x = 0, b1y = 0, b2x = 0, b2y = 0; int sp = 0, sc = 0;

                foreach (var tkn in p)
                {
                    if (tkn.StartsWith("px=")) px = float.Parse(tkn.Substring(3), CultureInfo.InvariantCulture);
                    else if (tkn.StartsWith("cy=")) cy = float.Parse(tkn.Substring(3), CultureInfo.InvariantCulture);
                    else if (tkn.StartsWith("b1=")) { var xy = tkn.Substring(3).Split(','); b1x = float.Parse(xy[0], CultureInfo.InvariantCulture); b1y = float.Parse(xy[1], CultureInfo.InvariantCulture); }
                    else if (tkn.StartsWith("b2=")) { var xy = tkn.Substring(3).Split(','); b2x = float.Parse(xy[0], CultureInfo.InvariantCulture); b2y = float.Parse(xy[1], CultureInfo.InvariantCulture); }
                    else if (tkn.StartsWith("sp=")) sp = int.Parse(tkn.Substring(3), CultureInfo.InvariantCulture);
                    else if (tkn.StartsWith("sc=")) sc = int.Parse(tkn.Substring(3), CultureInfo.InvariantCulture);
                }

                _sv_playerY = px; _sv_cpuY = cy;
                _sv_b1x = b1x; _sv_b1y = b1y;
                _sv_b2x = b2x; _sv_b2y = b2y;
                _sv_sp = sp; _sv_sc = sc;
                _lastStateAt = DateTime.UtcNow;
            }
            catch { /* ignore */ }
        }

        private void SendInput()
        {
            if (!_connected || _sw == null) return;
            bool up = goUp, down = goDown;
            if (up == _lastUp && down == _lastDown) return;
            _lastUp = up; _lastDown = down;
            try { _sw.WriteLine($"INPUT up={(up ? 1 : 0)} down={(down ? 1 : 0)}"); }
            catch { _connected = false; }
        }

        // ─────────── 게임 스텝
        private void Step()
        {
            padMargin = FieldMargin + 10f;

            var fr = FieldRect;
            if (fr.Width < 10 || fr.Height < 10) return;

            bool netAlive = _connected && (DateTime.UtcNow - _lastStateAt) < TimeSpan.FromSeconds(2);
            bool inCountdown = DateTime.UtcNow < _kickoffUntil;

            if (netAlive)
            {
                playerY = _sv_playerY;
                cpuY = _sv_cpuY;
                p1 = new PointF(_sv_b1x, _sv_b1y);
                p2 = new PointF(_sv_b2x, _sv_b2y);
                playerScore = _sv_sp;
                cpuScore = _sv_sc;
                return;
            }

            if (!inCountdown)
            {
                if (goUp) playerY -= paddleSpeed;
                if (goDown) playerY += paddleSpeed;
                playerY = Clamp(playerY, fr.Top, fr.Bottom - padH);

                float targetY = NearestBallCenterY();
                float cpuCenter = cpuY + padH / 2f;
                if (cpuCenter < targetY) cpuY += paddleSpeed * 0.92f;
                else if (cpuCenter > targetY) cpuY -= paddleSpeed * 0.92f;
                cpuY = Clamp(cpuY, fr.Top, fr.Bottom - padH);

                MoveBall(ref p1, ref v1);
                MoveBall(ref p2, ref v2);
            }
        }

        private void MoveBall(ref PointF p, ref PointF v)
        {
            p.X += v.X; p.Y += v.Y;

            var fr = FieldRect;

            if (p.Y <= fr.Top) { p.Y = fr.Top; v.Y = Math.Abs(v.Y); }
            if (p.Y + ballSize.Height >= fr.Bottom)
            { p.Y = fr.Bottom - ballSize.Height; v.Y = -Math.Abs(v.Y); }

            if (p.X <= fr.Left)
            { cpuScore++; if (cpuScore >= WinScore) { t.Stop(); return; } CenterBall(ref p, ref v, true); return; }
            if (p.X + ballSize.Width >= fr.Right)
            { playerScore++; if (playerScore >= WinScore) { t.Stop(); return; } CenterBall(ref p, ref v, false); return; }

            RectangleF padL = PlayerPadRect;
            RectangleF padR = CpuPadRect;
            RectangleF b = new RectangleF(p, ballSize);

            if (b.IntersectsWith(padL) && v.X < 0)
            { v.X = Math.Abs(v.X) + 0.6f; v.Y += HitAngleDelta(b, padL); p.X = padL.Right; }

            if (b.IntersectsWith(padR) && v.X > 0)
            { v.X = -Math.Abs(v.X) - 0.6f; v.Y += HitAngleDelta(b, padR); p.X = padR.Left - ballSize.Width; }

            v.X = Clamp(v.X, -18f, 18f);
            v.Y = Clamp(v.Y, -14f, 14f);
        }

        // ─────────── 필드/패들 좌표(패널 제외)
        private RectangleF FieldRect
        {
            get
            {
                int leftW = _leftPanel?.Width ?? 0;
                int rightW = _rightPanel?.Width ?? 0;
                int topH = (_uiBar?.Height ?? 0) + (_scoreBar?.Height ?? 0);

                return new RectangleF(
                    FieldMargin + leftW,
                    FieldMargin + topH,
                    ClientSize.Width - leftW - rightW - FieldMargin * 2f,
                    ClientSize.Height - topH - FieldMargin * 2f
                );
            }
        }

        private RectangleF PlayerPadRect
        {
            get
            {
                float w = GetPaddleWidth(imgGkL);
                var fr = FieldRect;
                return new RectangleF(fr.Left + padMargin - 10f, playerY, w, padH);
            }
        }
        private RectangleF CpuPadRect
        {
            get
            {
                float w = GetPaddleWidth(imgGkR ?? imgGkL);
                var fr = FieldRect;
                return new RectangleF(fr.Right - padMargin - w + 10f, cpuY, w, padH);
            }
        }
        private float GetPaddleWidth(Image img) => (img == null) ? 22f : (padH * img.Width / img.Height);

        private float NearestBallCenterY()
        {
            float cpuX = CpuPadRect.X;
            float c1 = Math.Abs((p1.X + ballSize.Width / 2f) - cpuX);
            float c2 = Math.Abs((p2.X + ballSize.Width / 2f) - cpuX);
            PointF t = (c1 <= c2) ? p1 : p2;
            return t.Y + ballSize.Height / 2f;
        }
        private void CenterBall(ref PointF p, ref PointF v, bool toRight)
        {
            var fr = FieldRect;
            p = new PointF(
                fr.Left + (fr.Width - ballSize.Width) / 2f,
                fr.Top + (fr.Height - ballSize.Height) / 2f
            );
            int tick = Environment.TickCount;
            int sign = ((tick & 1) == 0) ? 1 : -1;
            float dy = 4 + (tick % 5), dx = 7 + ((tick / 3) % 4);
            v = new PointF(toRight ? dx : -dx, sign * dy);
        }
        private static float HitAngleDelta(RectangleF ball, RectangleF pad)
        {
            float bCenter = ball.Top + ball.Height / 2f;
            float pCenter = pad.Top + pad.Height / 2f;
            float norm = (bCenter - pCenter) / (pad.Height / 2f);
            return norm * 4f;
        }
        private static float Clamp(float v, float lo, float hi) => (v < lo) ? lo : (v > hi) ? hi : v;

        // ─────────── 렌더링(폼 OnPaint)
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            var fr = FieldRect;
            if (fr.Width <= 1 || fr.Height <= 1) return;

            // 잔디
            DrawGrass(g, fr);
            // 라인/마킹
            DrawPitchLines(g, fr);
            // 골대
            DrawGoals(g, fr);
            // 패들(골키퍼)
            DrawKeeper(g, PlayerPadRect, imgGkL, flipX: false);
            DrawKeeper(g, CpuPadRect, imgGkR ?? imgGkL, flipX: (imgGkR == null && _chkMirrorRight.Checked));
            // 공
            DrawSoccerBall(g, p1);
            DrawSoccerBall(g, p2);

            // 카운트다운 연출
            if (DateTime.UtcNow < _kickoffUntil)
            {
                var left = Math.Ceiling((_kickoffUntil - DateTime.UtcNow).TotalSeconds);
                using (var back = new SolidBrush(Color.FromArgb(120, Color.Black)))
                using (var text = new SolidBrush(Color.Orange))
                using (var f = new Font("Segoe UI", 28, FontStyle.Bold))
                {
                    g.FillRectangle(back, Rectangle.Round(fr));
                    var s = left.ToString(CultureInfo.InvariantCulture);
                    var size = g.MeasureString(s, f);
                    g.DrawString(s, f, text,
                        fr.Left + (fr.Width - size.Width) / 2f,
                        fr.Top + (fr.Height - size.Height) / 2f);
                }
            }

            // 상태 점
            bool alive = _connected && (DateTime.UtcNow - _lastStateAt) < TimeSpan.FromSeconds(2);
            var col = alive ? Color.Lime : (_connected ? Color.Gold : Color.Red);
            using (var b = new SolidBrush(col)) g.FillEllipse(b, fr.Right - 12, fr.Top + 4, 8, 8);
        }

        // ─────────── 그리기 유틸
        private void DrawGrass(Graphics g, RectangleF r)
        {
            if (imgGrass != null)
            {
                using (var tx = new TextureBrush(imgGrass, WrapMode.Tile))
                    g.FillRectangle(tx, r);
            }
            else
            {
                int stripes = 12;
                float h = r.Height / stripes;
                for (int i = 0; i < stripes; i++)
                {
                    var rr = new RectangleF(r.Left, r.Top + i * h, r.Width, h);
                    Color c1 = (i % 2 == 0) ? Color.FromArgb(28, 130, 28) : Color.FromArgb(24, 110, 24);
                    using (var brush = new LinearGradientBrush(rr, c1, ControlPaint.Dark(c1, .12f), 90f))
                        g.FillRectangle(brush, rr);
                }
            }
        }

        private void DrawPitchLines(Graphics g, RectangleF r)
        {
            using (var pen = new Pen(Color.White, 2f))
            {
                g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                g.DrawLine(pen, r.X + r.Width / 2f, r.Y, r.X + r.Width / 2f, r.Bottom);

                float ccR = 60f;
                g.DrawEllipse(pen, r.X + r.Width / 2f - ccR, r.Y + r.Height / 2f - ccR, ccR * 2, ccR * 2);
                using (var wb = new SolidBrush(Color.White))
                    g.FillEllipse(wb, r.X + r.Width / 2f - 3, r.Y + r.Height / 2f - 3, 6, 6);

                float pBoxW = 120f, pBoxH = r.Height * 0.6f;
                float sixW = 40f, sixH = r.Height * 0.32f;

                var lp = new RectangleF(r.Left, r.Top + (r.Height - pBoxH) / 2f, pBoxW, pBoxH);
                var ls = new RectangleF(r.Left, r.Top + (r.Height - sixH) / 2f, sixW, sixH);
                var rp = new RectangleF(r.Right - pBoxW, r.Top + (r.Height - pBoxH) / 2f, pBoxW, pBoxH);
                var rs = new RectangleF(r.Right - sixW, r.Top + (r.Height - sixH) / 2f, sixW, sixH);

                g.DrawRectangle(pen, lp.X, lp.Y, lp.Width, lp.Height);
                g.DrawRectangle(pen, ls.X, ls.Y, ls.Width, ls.Height);
                g.DrawRectangle(pen, rp.X, rp.Y, rp.Width, rp.Height);
                g.DrawRectangle(pen, rs.X, rs.Y, rs.Width, rs.Height);

                using (var wb = new SolidBrush(Color.White))
                {
                    g.FillEllipse(wb, lp.Right + 44 - 3, r.Y + r.Height / 2f - 3, 6, 6);
                    g.FillEllipse(wb, rp.Left - 44 - 3, r.Y + r.Height / 2f - 3, 6, 6);
                }

                // 코너 라운드(아크)
                float caR = 8f;
                g.DrawArc(pen, r.Left - caR, r.Top - caR, caR * 2f, caR * 2f, 0f, 90f);
                g.DrawArc(pen, r.Right - caR, r.Top - caR, caR * 2f, caR * 2f, 90f, 90f);
                g.DrawArc(pen, r.Left - caR, r.Bottom - caR, caR * 2f, caR * 2f, 270f, 90f);
                g.DrawArc(pen, r.Right - caR, r.Bottom - caR, caR * 2f, caR * 2f, 180f, 90f);

            }
        }

        private void DrawGoals(Graphics g, RectangleF r)
        {
            using (var bar = new SolidBrush(Color.White))
            {
                float gy = r.Top + (r.Height - 7 * padH / 10f) / 2f;
                float gh = 7 * padH / 10f;

                float gxL = r.Left;
                g.FillRectangle(bar, gxL - GoalDepth, gy, GoalPostWidth, gh);
                g.FillRectangle(bar, gxL - GoalPostWidth, gy, GoalPostWidth, gh);
                g.FillRectangle(bar, gxL - GoalDepth, gy, GoalDepth, GoalPostWidth);

                float gxR = r.Right;
                g.FillRectangle(bar, gxR, gy, GoalPostWidth, gh);
                g.FillRectangle(bar, gxR + GoalDepth - GoalPostWidth, gy, GoalPostWidth, gh);
                g.FillRectangle(bar, gxR, gy, GoalDepth, GoalPostWidth);
            }
        }

        private void DrawKeeper(Graphics g, RectangleF rect, Image sprite, bool flipX)
        {
            if (sprite != null)
            {
                if (flipX)
                {
                    g.TranslateTransform(rect.X + rect.Width / 2f, rect.Y + rect.Height / 2f);
                    g.ScaleTransform(-1, 1);
                    g.TranslateTransform(-(rect.X + rect.Width / 2f), -(rect.Y + rect.Height / 2f));
                    DrawImageFit(g, sprite, rect, true);
                    g.ResetTransform();
                }
                else
                {
                    DrawImageFit(g, sprite, rect, true);
                }
            }
            else
            {
                using (GraphicsPath gp = RoundedRect(rect, 14f))
                using (var br = new SolidBrush(Color.Gold))
                using (var pen = new Pen(Color.Black, 1.5f))
                { g.FillPath(br, gp); g.DrawPath(pen, gp); }
            }
        }

        private void DrawSoccerBall(Graphics g, PointF pos)
        {
            RectangleF r = new RectangleF(pos, ballSize);
            if (imgBall != null)
            {
                Region oldClip = g.Clip;
                using (var gp = new GraphicsPath()) { gp.AddEllipse(r); g.SetClip(gp, CombineMode.Replace); }
                DrawImageFit(g, imgBall, r, true);
                g.SetClip(oldClip, CombineMode.Replace);
                using (var pen = new Pen(Color.Black, 1.5f)) g.DrawEllipse(pen, r);
            }
            else
            {
                using (var wb = new SolidBrush(Color.White)) g.FillEllipse(wb, r);
                using (var pen = new Pen(Color.Black, 1.5f)) g.DrawEllipse(pen, r);
            }
        }

        private static void DrawImageFit(Graphics g, Image img, RectangleF dst, bool keepAspect)
        {
            if (img == null) return;
            RectangleF draw = dst;
            if (keepAspect)
            {
                float arS = (float)img.Width / img.Height, arD = dst.Width / dst.Height;
                if (arS > arD)
                { float h = dst.Width / arS; draw = new RectangleF(dst.X, dst.Y + (dst.Height - h) / 2f, dst.Width, h); }
                else
                { float w = dst.Height * arS; draw = new RectangleF(dst.X + (dst.Width - w) / 2f, dst.Y, w, dst.Height); }
            }
            g.DrawImage(img, draw);
        }

        private static GraphicsPath RoundedRect(RectangleF b, float r)
        {
            float d = r * 2f; var p = new GraphicsPath();
            p.StartFigure();
            p.AddArc(b.X, b.Y, d, d, 180, 90);
            p.AddArc(b.Right - d, b.Y, d, d, 270, 90);
            p.AddArc(b.X + b.Width - d, b.Y + b.Height - d, d, d, 0, 90);
            p.AddArc(b.X, b.Y + b.Height - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private static void LoadTexture(ref Image img, string path, bool transparentBlack = false)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) { img = null; return; }
                var raw = Image.FromFile(path);
                img = transparentBlack ? MakeTransparentByColor(raw, Color.Black, 16) : raw;
                if (transparentBlack && raw != null && !ReferenceEquals(img, raw)) raw.Dispose();
            }
            catch { img = null; }
        }
        private static Image MakeTransparentByColor(Image src, Color key, int tol = 12)
        {
            var bmp = new Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, src.Width, src.Height);
            for (int y = 0; y < bmp.Height; y++)
                for (int x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    if (Math.Abs(c.R - key.R) <= tol &&
                        Math.Abs(c.G - key.G) <= tol &&
                        Math.Abs(c.B - key.B) <= tol)
                        bmp.SetPixel(x, y, Color.FromArgb(0, c.R, c.G, c.B));
                }
            return bmp;
        }
        private bool PickAndLoadImage(ref Image slot, bool transparentBlack, out string selectedPath)
        {
            selectedPath = "";
            using (var dlg = new OpenFileDialog())
            {
                dlg.Filter = "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All Files|*.*";
                dlg.Title = "이미지 선택";
                if (dlg.ShowDialog(this) != DialogResult.OK) return false;

                try { slot?.Dispose(); } catch { }
                selectedPath = dlg.FileName;

                try
                {
                    var raw = Image.FromFile(selectedPath);
                    if (transparentBlack) { slot = MakeTransparentByColor(raw, Color.Black, 16); raw.Dispose(); }
                    else { slot = raw; }
                    return true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"이미지 로드 실패:\n{ex.Message}", "오류",
                                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                    slot = null; selectedPath = "";
                    return false;
                }
            }
        }

        private void UpdateStatusLabel()
        {
            bool alive = _connected && (DateTime.UtcNow - _lastStateAt) < TimeSpan.FromSeconds(2);
            var txt = alive ? "NET: Connected" : (_connected ? "NET: NoState" : "NET: Disconnected");
            _lblStatus.Text = txt;
            _lblStatus.ForeColor = alive ? Color.Lime : (_connected ? Color.Gold : Color.OrangeRed);
            if (_lblNetSmall != null) _lblNetSmall.Text = txt;
        }

        // ★ 누락되어 오류 났던 부분: 점수판/카운트다운/네트상태 갱신
        private void UpdateScoreBarText()
        {
            if (_lblScoreP1 != null) _lblScoreP1.Text = playerScore.ToString("00");
            if (_lblScoreP2 != null) _lblScoreP2.Text = cpuScore.ToString("00");

            // 카운트다운/상태 문구
            string mid;
            if (DateTime.UtcNow < _kickoffUntil)
            {
                var left = Math.Ceiling((_kickoffUntil - DateTime.UtcNow).TotalSeconds);
                mid = $"KICKOFF IN {left:0}";
            }
            else
            {
                mid = "PLAY!";
            }
            if (_lblCenter != null) _lblCenter.Text = mid;

            // 네트 상태 작은 라벨도 동기화
            bool alive = _connected && (DateTime.UtcNow - _lastStateAt) < TimeSpan.FromSeconds(2);
            var txt = alive ? "NET: Connected" : (_connected ? "NET: NoState" : "NET: Disconnected");
            if (_lblNetSmall != null) _lblNetSmall.Text = txt;
        }

        private void UpdateImgHint()
        {
            if (_lblImgHint == null) return;
            _lblImgHint.Text =
                $"GK-L:{(imgGkL != null ? "OK" : "Default")} | " +
                $"GK-R:{(imgGkR != null ? "Custom" : _chkMirrorRight.Checked ? "Mirror(L)" : "Default")} | " +
                $"Ball:{(imgBall != null ? "Custom" : "Default")} | " +
                $"Grass:{(imgGrass != null ? "Custom" : "Default")}";
        }

        private void RecenterAll(bool forceCenterBalls)
        {
            var fr = FieldRect;
            if (fr.Width < 10 || fr.Height < 10) return;

            if (forceCenterBalls)
            {
                playerY = fr.Top + (fr.Height - padH) / 2f;
                cpuY = fr.Top + (fr.Height - padH) / 2f;
            }
            playerY = Clamp(playerY, fr.Top, fr.Bottom - padH);
            cpuY = Clamp(cpuY, fr.Top, fr.Bottom - padH);

            if (forceCenterBalls)
            {
                CenterBall(ref p1, ref v1, true);
                CenterBall(ref p2, ref v2, false);
            }
        }
    }
}
