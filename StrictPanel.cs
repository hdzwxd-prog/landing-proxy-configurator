using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GermanyProxyManager
{
    internal sealed partial class MainForm
    {
        private static readonly string StrictDir = Path.Combine(RouterDir, "StrictGermany");
        private Label strictStatus;
        private Label appRoutes;
        private bool strictBusy;
        private DateTime strictRecoveryAfter;
        private bool HasStrict { get { return File.Exists(Path.Combine(StrictDir, "isolation-install.json")); } }

        private void BuildStrictPanel()
        {
            // Application rules share the upstream selector and the apply/reconnect lifecycle.
            // The separate core is an implementation detail needed for the Germany-only rule.
            foreach (Control control in Controls) if (control.Top >= 500) control.Top += 190;
            Panel card = CreateCard(new Point(28, 490), new Size(1044, 180));
            Controls.Add(card);
            card.Controls.Add(CreateSectionTitle("应用规则 · 目标出口", new Point(24, 10)));
            appRoutes = new Label { Location = new Point(24, 46), Size = new Size(995, 84), ForeColor = Navy,
                Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Regular, GraphicsUnit.Pixel) };
            strictStatus = new Label { Location = new Point(24, 132), Size = new Size(995, 44), ForeColor = Orange,
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Regular, GraphicsUnit.Pixel) };
            card.Controls.Add(appRoutes); card.Controls.Add(strictStatus);
            RefreshStrictPanel();
        }
        private static string ReadStrictChoice()
        {
            try { return File.ReadAllText(Path.Combine(StrictDir,"upstream-choice.txt")).Trim(); } catch { return "unknown"; }
        }
        private static string UpstreamName(string choice)
        {
            return choice == "wanda" ? "Wanda :7892" : choice == "clash" ? "Clash" : "未知（待检查）";
        }
        private async Task ApplyIntegratedAsync()
        {
            if (routeBusy || strictBusy) return;
            if (ReadMode() == "off") { resultLabel.Text = "请先选择转发模式，再应用统一配置。"; resultLabel.ForeColor = Orange; return; }
            try {
                string endpoint = NormalizeEndpoint(stagedClashEndpoint);
                string choice = UpstreamChoiceFromIndex(upstreamChoiceBox.SelectedIndex);
                string landing = landingChoiceBox.SelectedIndex == 1 ? "nas04" : "germany";
                if (!IsListening(18484)) {
                    routeBusy = true; SetRouteControls(false);
                    try {
                        await Task.Run(delegate { RunHiddenChecked("powershell.exe",
                            "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + RestartScript + "\""); });
                    } catch {
                        // Recovery can start the core while the old route is unhealthy.
                        // In that case the user's newly selected pair is still allowed to be tested.
                        if (!IsListening(18484)) throw;
                    } finally { routeBusy = false; SetRouteControls(true); }
                }
                InvalidateExits();
                await ApplyRouteAsync(Path.Combine(RouterDir,"Set-IntegratedRoute.ps1"),
                    "-Choice " + choice + " -Endpoint \"" + endpoint + "\" -Landing " + landing);
                // Never turn an operation's failure into green based only on a listening socket.
                RefreshStrictPanel();
            } catch (Exception ex) { resultLabel.Text = ex.Message; resultLabel.ForeColor = Red; }
        }
        private async Task RecoverStrictAsync()
        {
            if (routeBusy || strictBusy || allowExit || ReadMode() == "off" || IsListening(18485)) return;
            strictBusy = true;
            strictExit = null;
            SetRouteControls(false);
            strictStatus.Text = "正在恢复 Firefox / Claude 专用入口…";
            strictStatus.ForeColor = Orange;
            try {
                await Task.Run(delegate { RunHiddenChecked("powershell.exe",
                    "-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"" + Path.Combine(StrictDir,"Start-StrictGermany.ps1") + "\""); });
                await MeasureExitAsync(true);
            } catch (Exception) {
                strictExit = new ExitMeasurement(RouteKey(true), null, "专用入口恢复失败");
            }
            finally {
                strictBusy = false;
                SetRouteControls(true);
                RefreshStatus();
                RefreshStrictPanel();
            }
        }
        private void RefreshStrictPanel()
        {
            if (strictStatus == null || strictBusy || routeBusy) return;
            string regular = UpstreamName(ReadUpstreamChoice());
            string protectedUpstream = UpstreamName(ReadStrictChoice());
            appRoutes.Text = "Firefox / Claude 桌面 → " + protectedUpstream + " → 固定德国 192.248.188.234（入口 18485），失败断网\n"
                + "Edge → " + (edgeLandingCheck.Checked ? regular + " → " + (ReadLandingChoice() == "nas04" ? "NAS04" : "德国") + "（仅已确认连接的 Edge 配置；出口另查）" : "未请求接管；浏览器实际状态见会话确认") + "\n"
                + "Claude Code：代理设置不等于完整隔离；原生引擎及其子进程尚未全部验收。";
            if (!HasStrict) { strictStatus.Text = "Firefox / Claude 的系统隔离尚未安装，不能视为已受保护。"; strictStatus.ForeColor = Red; return; }
            if (ReadMode() == "off") { strictStatus.Text = "落地已关闭"; strictStatus.ForeColor = Gray; return; }
            if (!IsListening(18485)) {
                strictStatus.Text = "德国应用服务未运行，保持网络限制。启用模式后点“应用全部设置 / 重新连接”。";
                strictStatus.ForeColor = Red;
                try {
                    if (IsHandleCreated && !allowExit && ReadMode() != "off" && DateTime.Now > strictRecoveryAfter && File.ReadAllText(Path.Combine(StrictDir,"enabled.txt")).Trim() == "true") {
                        strictRecoveryAfter = DateTime.Now.AddSeconds(20);
                        BeginInvoke(new Action(async delegate { await RecoverStrictAsync(); }));
                    }
                } catch { }
            }
            else if (ReadStrictChoice() != ReadUpstreamChoice()) {
                strictStatus.Text = "旧配置的上游不一致：请在上方选定上游并应用全部设置。当前连接未自动切换。";
                strictStatus.ForeColor = Orange;
            }
            else {
                strictStatus.Text = strictSummary.Text;
                strictStatus.ForeColor = strictSummary.ForeColor;
            }
        }
    }
}
