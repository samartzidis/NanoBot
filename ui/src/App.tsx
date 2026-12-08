import React, { useEffect, useState } from 'react';
import { BrowserRouter, Routes, Route, Link, useLocation } from 'react-router-dom';
import { AppBar, Toolbar, Typography, Button, Container, Box } from '@mui/material';
import logo from './assets/logo.png';
import AgentsConfig from './pages/AgentsConfig';
import SystemConfig from './pages/SystemConfig';
import MemoryConfig from './pages/MemoryConfig';
import LogsConfig from './pages/LogsConfig';
import ImageUpload from './pages/ImageUpload';
import WifiSetup from './pages/WifiSetup';
import SystemStatusCards from './components/SystemStatusCards';
import { apiBaseUrl } from './config';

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
  maxWidth: 'min(60vw, 480px)',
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
        <img src={logo} alt="" aria-hidden style={logoImageStyle} />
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
