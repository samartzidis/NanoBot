import React, { useCallback, useEffect, useState } from 'react';
import {
  Alert,
  Box,
  Button,
  Checkbox,
  CircularProgress,
  FormControlLabel,
  List,
  ListItemButton,
  ListItemText,
  Stack,
  TextField,
  Typography,
} from '@mui/material';
import {
  SignalWifi1Bar,
  SignalWifi1BarLock,
  SignalWifi2Bar,
  SignalWifi2BarLock,
  SignalWifi3Bar,
  SignalWifi3BarLock,
  SignalWifi4Bar,
  SignalWifi4BarLock,
} from '@mui/icons-material';
import { apiBaseUrl } from '../config';

interface WifiNetwork {
  ssid: string;
  signal: number;
  secured: boolean;
}

interface WifiStatus {
  setupMode: boolean;
  ssid: string | null;
  lastError: string | null;
  connecting: boolean;
}

const STATUS_POLL_MS = 3000;

// The phone-style WiFi icon for a signal strength (0-100), with a lock for secured networks.
const OPEN_ICONS = [SignalWifi1Bar, SignalWifi2Bar, SignalWifi3Bar, SignalWifi4Bar];
const SECURED_ICONS = [SignalWifi1BarLock, SignalWifi2BarLock, SignalWifi3BarLock, SignalWifi4BarLock];

function SignalIcon({ signal, secured }: { signal: number; secured: boolean }) {
  const bars = signal >= 75 ? 4 : signal >= 50 ? 3 : signal >= 25 ? 2 : 1;
  const Icon = (secured ? SECURED_ICONS : OPEN_ICONS)[bars - 1];
  return (
    <Icon
      fontSize="small"
      color="action"
      titleAccess={`${secured ? 'Secured' : 'Open'}, signal ${signal}%`}
    />
  );
}

const WifiSetup: React.FC = () => {
  const [status, setStatus] = useState<WifiStatus | null>(null);
  const [networks, setNetworks] = useState<WifiNetwork[]>([]);
  const [selected, setSelected] = useState<WifiNetwork | null>(null);
  const [otherNetwork, setOtherNetwork] = useState(false);
  const [manualSsid, setManualSsid] = useState('');
  const [manualSecured, setManualSecured] = useState(true);
  const [hidden, setHidden] = useState(false);
  const [password, setPassword] = useState('');
  const [pin, setPin] = useState('');
  const [busy, setBusy] = useState(false);
  const [submitted, setSubmitted] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const loadStatus = useCallback(async () => {
    try {
      const response = await fetch(`${apiBaseUrl}/api/Network/Status`);
      if (response.ok) setStatus(await response.json());
    } catch {
      // The phone is not on the hotspot (e.g. while NanoBot switches networks); try again later.
    }
  }, []);

  useEffect(() => {
    loadStatus();
    fetch(`${apiBaseUrl}/api/Network/Networks`)
      .then(r => (r.ok ? r.json() : []))
      .then(setNetworks)
      .catch(() => setNetworks([]));
    const timer = setInterval(loadStatus, STATUS_POLL_MS);
    return () => clearInterval(timer);
  }, [loadStatus]);

  // A failed attempt brings the hotspot back; once the phone has rejoined, show why it failed.
  useEffect(() => {
    if (submitted && status && !status.connecting && status.lastError) {
      setSubmitted(false);
      setError(status.lastError);
    }
  }, [submitted, status]);

  const ssid = otherNetwork ? manualSsid.trim() : selected?.ssid ?? '';
  const needsPassword = otherNetwork ? manualSecured : selected?.secured ?? false;
  const passwordValid = !needsPassword || (password.length >= 8 && password.length <= 63);
  const pinValid = /^\d{4}$/.test(pin);
  const canConnect = ssid.length > 0 && passwordValid && pinValid && !busy;

  const choose = (network: WifiNetwork | null) => {
    setSelected(network);
    setOtherNetwork(network === null);
    setPassword('');
    setError(null);
  };

  const connect = async () => {
    setError(null);
    setBusy(true);
    try {
      const response = await fetch(`${apiBaseUrl}/api/Network/Connect`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ ssid, password: needsPassword ? password : '', hidden: otherNetwork && hidden, pin }),
      });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        throw new Error(body?.error ?? `Request failed (${response.status}).`);
      }
      setSubmitted(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Request failed.');
    } finally {
      setBusy(false);
    }
  };

  if (status && !status.setupMode && !submitted) {
    return (
      <Stack spacing={2} sx={{ maxWidth: 480, mx: 'auto' }}>
        <Typography variant="h5">WiFi setup</Typography>
        <Alert severity="info">NanoBot is connected to a network, so WiFi setup is not active.</Alert>
      </Stack>
    );
  }

  if (submitted) {
    return (
      <Stack spacing={2} sx={{ maxWidth: 480, mx: 'auto' }}>
        <Typography variant="h5">Connecting to {ssid}…</Typography>
        <Alert severity="info">
          NanoBot is switching networks, so your phone will now disconnect from {status?.ssid ?? 'the NanoBot hotspot'}.
          When NanoBot has connected, it will say "Connected". If it says it could not connect, join{' '}
          {status?.ssid ?? 'the NanoBot hotspot'} again and this page will show what went wrong.
        </Alert>
        <Box sx={{ display: 'flex', justifyContent: 'center' }}>
          <CircularProgress />
        </Box>
      </Stack>
    );
  }

  return (
    <Stack spacing={2} sx={{ maxWidth: 480, mx: 'auto', alignItems: 'stretch' }}>
      <Typography variant="h5">WiFi setup</Typography>
      <Typography variant="body2" color="text.secondary">
        Choose the WiFi network NanoBot should join.
      </Typography>

      {error && <Alert severity="error">{error}</Alert>}

      {/* Scrolls on its own, so the fields and the Connect button stay within reach on a phone. */}
      <List
        dense
        sx={{ border: 1, borderColor: 'divider', borderRadius: 1, maxHeight: 'min(20vh, 160px)', overflowY: 'auto', py: 0 }}
      >
        {networks.length === 0 && (
          <ListItemText sx={{ px: 2, py: 1 }} secondary="No networks found. Use 'Other network' to type the name." />
        )}
        {networks.map(n => (
          <ListItemButton key={n.ssid} selected={!otherNetwork && selected?.ssid === n.ssid} onClick={() => choose(n)}>
            <ListItemText primary={n.ssid} />
            <SignalIcon signal={n.signal} secured={n.secured} />
          </ListItemButton>
        ))}
      </List>
      <List dense sx={{ border: 1, borderColor: 'divider', borderRadius: 1, py: 0 }}>
        <ListItemButton selected={otherNetwork} onClick={() => choose(null)}>
          <ListItemText primary="Other network…" secondary="Type the network name" />
        </ListItemButton>
      </List>

      {otherNetwork && (
        <>
          <TextField label="Network name" value={manualSsid} onChange={e => setManualSsid(e.target.value)} autoComplete="off" />
          <FormControlLabel
            control={<Checkbox checked={manualSecured} onChange={e => setManualSecured(e.target.checked)} />}
            label="The network has a password"
          />
          <FormControlLabel
            control={<Checkbox checked={hidden} onChange={e => setHidden(e.target.checked)} />}
            label="Hidden network"
          />
        </>
      )}

      {needsPassword && ssid && (
        <TextField
          label="Password"
          type="password"
          value={password}
          onChange={e => setPassword(e.target.value)}
          error={password.length > 0 && !passwordValid}
          helperText={password.length > 0 && !passwordValid ? 'A WiFi password has 8 to 63 characters.' : ' '}
          autoComplete="off"
        />
      )}

      <TextField
        label="NanoBot's PIN"
        value={pin}
        onChange={e => setPin(e.target.value.replace(/\D/g, '').slice(0, 4))}
        helperText="The 4 digits NanoBot says. Say the wake word or press its button to hear them again."
        slotProps={{ htmlInput: { inputMode: 'numeric', autoComplete: 'off' } }}
      />

      <Button variant="contained" size="large" disabled={!canConnect} onClick={connect}>
        Connect
      </Button>
    </Stack>
  );
};

export default WifiSetup;
