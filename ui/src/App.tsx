import React, { useEffect, useState } from 'react';
import { BrowserRouter, Routes, Route, Link, useLocation } from 'react-router-dom';
import { AppBar, Toolbar, Typography, Button, Container, Box, Link as MuiLink } from '@mui/material';
import GitHubIcon from '@mui/icons-material/GitHub';
import NanoBotLogo, { LOGO_COLOR } from './components/NanoBotLogo';
import AgentsConfig from './pages/AgentsConfig';
import SystemConfig from './pages/SystemConfig';
import MemoryConfig from './pages/MemoryConfig';
import LogsConfig from './pages/LogsConfig';
import ImageUpload from './pages/ImageUpload';
import WifiSetup from './pages/WifiSetup';
import SystemStatusCards from './components/SystemStatusCards';
import { apiBaseUrl, projectUrl } from './config';

const logoBackgroundStyle: React.CSSProperties = {
  position: 'fixed',
  top: 0,
  left: 0,
  right: 0,
  bottom: 0,
  display: 'flex',
  alignItems: 'center',
  justifyContent: 'center',
  pointerEvents: 'none',
  zIndex: 0,
};

const logoImageStyle: React.CSSProperties = {
  // The PNG it replaced was 320 px wide and was never scaled up beyond that
  width: 'min(60vw, 320px)',
  height: 'auto',
  opacity: 0.06,
};

const AppContent: React.FC = () => {
  // The WiFi setup page is opened from the setup hotspot, where the other pages are blocked.
  const wifiSetup = useLocation().pathname.toLowerCase() === '/wifi';
  const [version, setVersion] = useState<string | null>(null);

  useEffect(() => {
    fetch(`${apiBaseUrl}/api/System/Version`)
      .then(r => (r.ok ? r.json() : null))
      .then(body => setVersion(body?.version ?? null))
      .catch(() => setVersion(null));
  }, []);

  return (
    <>
      <Box sx={{ position: 'relative', zIndex: 1, minHeight: '100vh' }}>
        <AppBar position="static">
          <Toolbar sx={{ flexWrap: 'wrap' }}>
            <Typography variant="h6" component="div" sx={{ flexGrow: 1 }}>
              {/* Takes the bar's text colour (white) */}
              <NanoBotLogo height={28} style={{ marginRight: 10, verticalAlign: 'middle' }} />
              NanoBot
              {version && (
                <Typography component="span" variant="caption" sx={{ ml: 1, opacity: 0.7 }}>
                  v{version}
                </Typography>
              )}
            </Typography>
            {!wifiSetup && (
              <>
                <Button color="inherit" component={Link} to="/">
                  Home
                </Button>
                <Button color="inherit" component={Link} to="/system">
                  System
                </Button>
                <Button color="inherit" component={Link} to="/agents">
                  Agents
                </Button>            
                <Button color="inherit" component={Link} to="/memory">
                  Memory
                </Button>
                <Button color="inherit" component={Link} to="/image">
                  Picture
                </Button>
                <Button color="inherit" component={Link} to="/logs">
                  Logs
                </Button>
              </>
            )}
          </Toolbar>
        </AppBar>

        <Container sx={{ mt: 3 }}>
          <Routes>
            <Route path="/" element={
              <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', paddingTop: 24, gap: 24 }}>
                <SystemStatusCards />
                <MuiLink
                  href={projectUrl}
                  target="_blank"
                  rel="noopener"
                  variant="body2"
                  color="text.secondary"
                  sx={{ display: 'inline-flex', alignItems: 'center', gap: 0.5 }}
                >
                  <GitHubIcon fontSize="small" />
                  NanoBot on GitHub
                </MuiLink>
              </div>
            } />
            <Route path="/system" element={<SystemConfig />} />
            <Route path="/agents" element={<AgentsConfig />} />            
            <Route path="/memory" element={<MemoryConfig />} />
            <Route path="/image" element={<ImageUpload />} />
            <Route path="/logs" element={<LogsConfig />} />
            <Route path="/wifi" element={<WifiSetup />} />
          </Routes>
        </Container>
      </Box>
      <div style={logoBackgroundStyle}>
        <NanoBotLogo height="auto" color={LOGO_COLOR} style={logoImageStyle} />
      </div>
    </>
  );
};

const App: React.FC = () => {
  return (
    <BrowserRouter>
      <AppContent />
    </BrowserRouter>
  );
};

export default App;
