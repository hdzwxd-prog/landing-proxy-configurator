"""Boundary regression checks; no real service, registry mutation, or account traffic."""
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[1]

class Boundaries(unittest.TestCase):
    def test_runtime_does_not_write_windows_proxy(self):
        for name in ("GermanyProxyManager.cs", "StrictPanel.cs", "strict/Start-StrictGermany.ps1", "strict/Set-StrictUpstream.ps1"):
            text = (ROOT / name).read_text(encoding="utf-8-sig")
            for forbidden in ('SetValue("Proxy', "SetValue('Proxy", "-Name ProxyEnable",
                              "-Name ProxyServer", "-Name ProxyOverride", "Set-SystemProxy"):
                self.assertNotIn(forbidden, text, (name, forbidden))

    def test_one_application_entry(self):
        for name in ("GermanyProxyManager.cs", "StrictPanel.cs", "ExitChecks.cs",
                     "edge-extension/controller.mjs", "App-Landing.Common.ps1", "Start-Claude-Landing.ps1"):
            text = (ROOT / name).read_text(encoding="utf-8-sig")
            for obsolete in ("18484", "Set-IntegratedRoute", "mode.txt", "landing-choice.txt"):
                self.assertNotIn(obsolete, text, name)

    def test_selected_exit_is_explicit_and_not_an_automatic_backup(self):
        panel = (ROOT / "StrictPanel.cs").read_text(encoding="utf-8-sig")
        apply = (ROOT / "strict/Set-StrictUpstream.ps1").read_text(encoding="utf-8-sig")
        check = (ROOT / "strict/Start-StrictGermany.ps1").read_text(encoding="utf-8-sig")
        self.assertIn(' -ExitServer " + selected', panel)
        self.assertIn('ReadExit() != selected', panel)
        for name in ("Germany-SSH", "Germany-VLESS"):
            self.assertIn("$config.rules=@('MATCH," + name + "')", apply)
            self.assertIn("MATCH," + name, check)
        self.assertIn("'dialer-proxy'='STRICT-UPSTREAM'", apply)
        self.assertIn("'host-key'=$trusted", apply)
        self.assertIn("$expected=@('212.121.132.230')", check)
        self.assertIn(" -notin $expected", check)
        self.assertNotIn("MATCH,DIRECT", apply)

    def test_manual_switch_does_not_wait_for_probe(self):
        panel = (ROOT / "StrictPanel.cs").read_text(encoding="utf-8-sig")
        form = (ROOT / "GermanyProxyManager.cs").read_text(encoding="utf-8-sig")
        check = (ROOT / "ExitChecks.cs").read_text(encoding="utf-8-sig")
        self.assertIn("exitChoiceBox.SelectionChangeCommitted", form)
        self.assertNotIn("exitChoiceBox.SelectedIndexChanged", form)
        self.assertIn("CancelExitProbe();", panel)
        self.assertIn("StartBackgroundProbe();", panel)
        self.assertNotIn("await TestExitAsync", panel)
        self.assertIn("if (activeProbe == probe)", check)
        self.assertIn("cancellation.Register(() => StopProbe(request))", check)
        self.assertIn("request.WaitForExit(9000)", check)
        self.assertIn("--proxy http://127.0.0.1:", check)
        self.assertIn('info.EnvironmentVariables.Remove("NO_PROXY")', check)
        self.assertIn("exitChoiceBox.Enabled = !routeBusy;", panel)

    def test_controller_is_scoped_to_the_local_core(self):
        apply = (ROOT / "strict/Set-StrictUpstream.ps1").read_text(encoding="utf-8-sig")
        self.assertIn("[Net.IPAddress]::Loopback", apply)
        self.assertIn("$api.OwningProcess -ne $core.Id", apply)
        self.assertIn("$req.Proxy=$null", apply)
        self.assertIn("$req.AllowAutoRedirect=$false", apply)
        self.assertIn("DELETE 'connections'", apply)
        self.assertIn("$active.rules[0].proxy -ne $expectedName", apply)
        check = (ROOT / "strict/Start-StrictGermany.ps1").read_text(encoding="utf-8-sig")
        self.assertIn("if($VerifyInManager -and !$CheckOnly)", check)
        self.assertIn("GetLastWriteTimeUtc($configPath) -ne $stamp", check)

    def test_runtime_does_not_enable_legacy_edge_policy(self):
        text = (ROOT / "GermanyProxyManager.cs").read_text(encoding="utf-8-sig")
        self.assertNotIn("Configure-Edge-Landing.ps1", text)
        self.assertIn("edgeLease.SetEnabled(enable)", text)
        self.assertIn("edgeLease.Dispose()", text)

    def test_stop_is_checked_not_fire_and_forget(self):
        text = (ROOT / "GermanyProxyManager.cs").read_text(encoding="utf-8-sig")
        block = text.split("private static void RunCleanup(")[1].split("private static void RunHiddenChecked")[0]
        self.assertNotIn("RunHidden(", block)
        self.assertIn("RunHiddenChecked(", block)

if __name__ == "__main__":
    unittest.main()
