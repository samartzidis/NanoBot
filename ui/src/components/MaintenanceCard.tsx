import React, { useEffect, useRef, useState } from 'react';
import {
  Alert, Button, Card, CardContent, CardHeader, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle,
  LinearProgress, Typography,
} from '@mui/material';

import { apiBaseUrl } from '../config';

interface ServiceInfo {
  canRestart: boolean;
  reason: string | null;
  // Changes with every start of NanoBot.
  instanceId: string;
}

const POLL_MS = 1500;
// How long to wait for NanoBot to come back before saying so.
const TIMEOUT_MS = 2 * 60 * 1000;

const fetchServiceInfo = async (): Promise<ServiceInfo> => {
  const response = await fetch(`${apiBaseUrl}/api/System/Service`, { cache: 'no-store' });
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
  return response.json();
};

// Maintenance actions for the robot; for now restarting the NanoBot service, so the card is shown only where
// NanoBot can do that (Linux, running as a systemd service as root). Same card structure as the others on the
// System page.
const MaintenanceCard: React.FC = () => {
  const [info, setInfo] = useState<ServiceInfo | null>(null);
  const [confirmOpen, setConfirmOpen] = useState(false);
  const [restarting, setRestarting] = useState(false);
  const [timedOut, setTimedOut] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const startedAt = useRef(0);

  useEffect(() => {
    fetchServiceInfo().then(setInfo).catch(() => setInfo(null));
  }, []);

  // Back once a NanoBot with a different instance id answers; then reload so the page starts afresh.
  useEffect(() => {
    if (!restarting || !info) return;
    const timer = setInterval(async () => {
      if (Date.now() - startedAt.current > TIMEOUT_MS) setTimedOut(true);
      try {
        const next = await fetchServiceInfo();
        if (next.instanceId !== info.instanceId) {
          clearInterval(timer);
          window.location.reload();
        }
      } catch {
        // still restarting
      }
    }, POLL_MS);
    return () => clearInterval(timer);
  }, [restarting, info]);

  const restart = async () => {
    setConfirmOpen(false);
    setError(null);
    try {
      const response = await fetch(`${apiBaseUrl}/api/System/Restart`, { method: 'POST' });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setError(body?.error ?? `HTTP ${response.status}`);
        return;
      }
      startedAt.current = Date.now();
      setTimedOut(false);
      setRestarting(true);
    } catch (e) {
      setError(`Could not restart: ${(e as Error).message}`);
    }
  };

  if (!info?.canRestart) return null;

  return (
    <Card sx={{ width: '100%', mb: '10px' }}>
      <CardHeader title="Maintenance" />
      <CardContent>
        <Typography>Restart NanoBot, for example after changing settings that only take effect at start-up.</Typography>
        <Button variant="outlined" color="warning" onClick={() => setConfirmOpen(true)} sx={{ mt: 2 }}>
          Restart NanoBot
        </Button>
      </CardContent>

      <Dialog open={confirmOpen} onClose={() => setConfirmOpen(false)}>
        <DialogTitle>Restart NanoBot?</DialogTitle>
        <DialogContent>
          <DialogContentText>
            NanoBot stops and starts again, which ends any conversation in progress. Unsaved changes on this page are
            lost.
          </DialogContentText>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setConfirmOpen(false)}>Cancel</Button>
          <Button onClick={restart} color="warning" variant="contained" autoFocus>Restart</Button>
        </DialogActions>
      </Dialog>

      <Dialog open={restarting}>
        <DialogTitle>Restarting NanoBot…</DialogTitle>
        <DialogContent sx={{ minWidth: 300 }}>
          <LinearProgress />
          {timedOut && (
            <Alert severity="warning" sx={{ mt: 2 }}>
              NanoBot has not come back yet. If it stays away, check the robot over SSH:
              <code> sudo journalctl -u NanoBot</code>.
            </Alert>
          )}
        </DialogContent>
      </Dialog>

      <Dialog open={error != null} onClose={() => setError(null)}>
        <DialogTitle>Restart failed</DialogTitle>
        <DialogContent>
          <DialogContentText>{error}</DialogContentText>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setError(null)}>Close</Button>
        </DialogActions>
      </Dialog>
    </Card>
  );
};

export default MaintenanceCard;
