import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  Alert, Box, Button, Card, CardContent, CardHeader, Dialog, DialogActions, DialogContent, DialogContentText, DialogTitle,
  LinearProgress, Link, Typography,
} from '@mui/material';

import { apiBaseUrl } from '../config';

interface SoftwareRelease {
  version: string;
  notes: string;
  publishedAt: string | null;
  htmlUrl: string | null;
  assetName: string | null;
  assetSize: number;
  targetFramework: string | null;
}

type UpdateState = 'Idle' | 'Downloading' | 'Installing' | 'Failed';

interface UpdateStatus {
  currentVersion: string;
  latest: SoftwareRelease | null;
  updateAvailable: boolean;
  canInstall: boolean;
  cannotInstallReason: string | null;
  lastChecked: string | null;
  checkError: string | null;
  state: UpdateState;
  downloadedBytes: number;
  totalBytes: number;
  error: string | null;
}

const STATUS_POLL_MS = 1500;
const RESTART_POLL_MS = 3000;
// How long to wait for NanoBot to come back with the new version before saying so.
const RESTART_TIMEOUT_MS = 5 * 60 * 1000;

const formatMb = (bytes: number) => `${(bytes / (1024 * 1024)).toFixed(1)} MB`;

// Shown on the home page: the installed version, the latest GitHub release and, on the robot, a button to install it.
const SoftwareUpdateCard: React.FC = () => {
  const [status, setStatus] = useState<UpdateStatus | null>(null);
  const [checking, setChecking] = useState(false);
  const [requestError, setRequestError] = useState<string | null>(null);
  const [confirmOpen, setConfirmOpen] = useState(false);
  // Set once the install is handed over: NanoBot restarts, and the page waits for this version.
  const [restartTarget, setRestartTarget] = useState<string | null>(null);
  const [restartTimedOut, setRestartTimedOut] = useState(false);
  const [restartDone, setRestartDone] = useState(false);
  const restartStartedAt = useRef<number>(0);

  // Asks GitHub for the latest release; only when the button is pressed.
  const check = useCallback(async () => {
    setChecking(true);
    setRequestError(null);
    try {
      const response = await fetch(`${apiBaseUrl}/api/Update/Check?force=true`, { method: 'POST' });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      setStatus(await response.json());
    } catch (e) {
      setRequestError(`Could not check for updates: ${(e as Error).message}`);
    } finally {
      setChecking(false);
    }
  }, []);

  // On page load only NanoBot's own status (installed version, an earlier check's result, an update in
  // progress); this does not contact GitHub.
  useEffect(() => {
    fetch(`${apiBaseUrl}/api/Update/Status`)
      .then(response => {
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        return response.json();
      })
      .then(setStatus)
      .catch(e => setRequestError(`Could not read the update status: ${(e as Error).message}`));
  }, []);

  // Once installing (also when the page is opened mid-install), NanoBot goes away and comes back.
  useEffect(() => {
    if (status?.state === 'Installing' && !restartTarget) {
      restartStartedAt.current = Date.now();
      setRestartTarget(status.latest?.version ?? '');
    }
  }, [status, restartTarget]);

  // While downloading, follow the progress.
  useEffect(() => {
    if (status?.state !== 'Downloading' || restartTarget) return;
    let failures = 0;
    const timer = setInterval(async () => {
      try {
        const response = await fetch(`${apiBaseUrl}/api/Update/Status`);
        if (!response.ok) throw new Error(`HTTP ${response.status}`);
        failures = 0;
        setStatus(await response.json());
      } catch {
        // Unreachable twice in a row: NanoBot was already stopped by the updater between two polls.
        if (++failures >= 2) setStatus(s => (s ? { ...s, state: 'Installing' } : s));
      }
    }, STATUS_POLL_MS);
    return () => clearInterval(timer);
  }, [status?.state, restartTarget]);

  useEffect(() => {
    if (!restartTarget || restartDone) return;
    const timer = setInterval(async () => {
      if (Date.now() - restartStartedAt.current > RESTART_TIMEOUT_MS) setRestartTimedOut(true);
      try {
        const response = await fetch(`${apiBaseUrl}/api/System/Version`, { cache: 'no-store' });
        if (!response.ok) return;
        const body = await response.json();
        if (body?.version === restartTarget) {
          setRestartDone(true);
          // Reload so the page itself comes from the new version too.
          setTimeout(() => window.location.reload(), 2000);
        }
      } catch {
        // still restarting
      }
    }, RESTART_POLL_MS);
    return () => clearInterval(timer);
  }, [restartTarget, restartDone]);

  const install = async () => {
    setConfirmOpen(false);
    setRequestError(null);
    const version = status?.latest?.version;
    try {
      const response = await fetch(`${apiBaseUrl}/api/Update/Install`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ version }),
      });
      const body = await response.json();
      if (!response.ok) {
        setRequestError(body?.error ?? `HTTP ${response.status}`);
        return;
      }
      setStatus(body);
    } catch (e) {
      setRequestError(`Could not start the update: ${(e as Error).message}`);
    }
  };

  const latest = status?.latest ?? null;
  const busy = status?.state === 'Downloading' || restartTarget != null;

  return (
    // Same structure as the JSON Forms group cards below it on the System page (Card, CardHeader, 10px gap).
    <Card sx={{ width: '100%', mb: '10px' }}>
      <CardHeader title="Software Update" />
      <CardContent>

        {!status && !requestError && <LinearProgress sx={{ mt: 2 }} />}

        {status && (
          <>
            <Typography>Installed version: v{status.currentVersion}</Typography>

            {restartTarget ? (
              <Box sx={{ mt: 2 }}>
                {restartDone ? (
                  <Alert severity="success">Updated to v{restartTarget}. Reloading the page…</Alert>
                ) : (
                  <>
                    <Typography>Installing v{restartTarget}; NanoBot is restarting…</Typography>
                    <LinearProgress sx={{ mt: 1 }} />
                    {restartTimedOut && (
                      <Alert severity="warning" sx={{ mt: 2 }}>
                        NanoBot has not come back yet. If it stays away, check the robot over SSH:
                        <code> journalctl -u nanobot-update</code> and <code>journalctl -u NanoBot</code>.
                        The previous version is kept next to the app directory as <code>NanoBot.prev</code>.
                      </Alert>
                    )}
                  </>
                )}
              </Box>
            ) : status.state === 'Downloading' ? (
              <Box sx={{ mt: 2 }}>
                <Typography>
                  Downloading v{latest?.version}: {formatMb(status.downloadedBytes)}
                  {status.totalBytes > 0 && ` of ${formatMb(status.totalBytes)}`}
                </Typography>
                <LinearProgress
                  sx={{ mt: 1 }}
                  variant={status.totalBytes > 0 ? 'determinate' : 'indeterminate'}
                  value={status.totalBytes > 0 ? (100 * status.downloadedBytes) / status.totalBytes : undefined}
                />
              </Box>
            ) : status.lastChecked == null ? (
              <Typography color="text.secondary" sx={{ mt: 1 }}>
                Press Check for updates to look for a new release.
              </Typography>
            ) : latest == null ? (
              <Typography color="text.secondary" sx={{ mt: 1 }}>
                {status.checkError ? 'Could not check for updates.' : 'No releases have been published yet.'}
              </Typography>
            ) : status.updateAvailable ? (
              <Box sx={{ mt: 1 }}>
                <Typography>
                  New version available: <b>v{latest.version}</b>
                  {latest.publishedAt && ` (${new Date(latest.publishedAt).toLocaleDateString()})`}
                </Typography>
                {latest.notes && (
                  <Typography component="div" variant="body2" sx={{ mt: 1, whiteSpace: 'pre-wrap' }}>
                    {latest.notes}
                  </Typography>
                )}
                {latest.htmlUrl && (
                  <Link href={latest.htmlUrl} target="_blank" rel="noopener" variant="body2">Release page</Link>
                )}
                {!status.canInstall && status.cannotInstallReason && (
                  <Alert severity="info" sx={{ mt: 2 }}>{status.cannotInstallReason}</Alert>
                )}
              </Box>
            ) : (
              <Typography color="text.secondary" sx={{ mt: 1 }}>
                NanoBot is up to date (latest release v{latest.version}).
              </Typography>
            )}

            {status.state === 'Failed' && status.error && !busy && (
              <Alert severity="error" sx={{ mt: 2 }}>Update failed: {status.error}</Alert>
            )}
            {status.checkError && !busy && (
              <Alert severity="warning" sx={{ mt: 2 }}>{status.checkError}</Alert>
            )}
          </>
        )}

        {requestError && <Alert severity="error" sx={{ mt: 2 }}>{requestError}</Alert>}

        {!busy && (
          <Box sx={{ display: 'flex', gap: 2, mt: 2 }}>
            {status?.updateAvailable && status.canInstall && latest && (
              <Button variant="contained" onClick={() => setConfirmOpen(true)}>
                Install v{latest.version}
              </Button>
            )}
            <Button variant="outlined" onClick={check} disabled={checking || !status}>
              {checking ? 'Checking…' : status?.lastChecked ? 'Check again' : 'Check for updates'}
            </Button>
          </Box>
        )}
      </CardContent>

      <Dialog open={confirmOpen} onClose={() => setConfirmOpen(false)}>
        <DialogTitle>Install v{latest?.version}?</DialogTitle>
        <DialogContent>
          <DialogContentText>
            NanoBot downloads the update ({latest ? formatMb(latest.assetSize) : ''}), then stops, installs it and
            starts again. This takes a few minutes, during which NanoBot cannot be used. Your settings and memories
            are kept.
          </DialogContentText>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setConfirmOpen(false)}>Cancel</Button>
          <Button onClick={install} variant="contained" autoFocus>Install</Button>
        </DialogActions>
      </Dialog>
    </Card>
  );
};

export default SoftwareUpdateCard;
