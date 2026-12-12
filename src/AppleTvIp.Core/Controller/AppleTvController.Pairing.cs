using System;
using AppleTvIp.Core.Codec;
using AppleTvIp.Core.Companion;
using AppleTvIp.Core.Platform;

namespace AppleTvIp.Core.Controller
{
    // Pair-verify (every connect) and pair-setup (the Pair button and a PIN).
    public sealed partial class AppleTvController
    {
        /// <summary>After a pairing that ends without new credentials, reconnect with the saved ones this much later.</summary>
        internal static readonly TimeSpan PairingFallbackDelay = TimeSpan.FromSeconds(30);

        /// <summary>The Apple TV's answer (pair-setup M2) is given up on this long after the request.</summary>
        internal static readonly TimeSpan PairingStepTimeout = TimeSpan.FromSeconds(15);

        /// <summary>How long the PIN shown on the TV is waited for.</summary>
        internal static readonly TimeSpan PinTimeout = TimeSpan.FromMinutes(5);

        /// <summary>M1, M3, M5: that request is out and its answer awaited. Pin: the PIN is awaited. Working: computing.</summary>
        private enum PairStep { M1, Pin, Working, M3, M5 }

        private PairVerify _verify;
        private Credentials _creds;
        private PairSetup _setup;
        private bool _pairing;
        private PairStep _pairStep;
        private bool _pinReady;
        private string _pin = "";
        private ICancelable _fallback;

        // ------------------------------------------------------------ pair-verify

        private void StartVerify(Credentials creds)
        {
            _state = State.Verifying;
            Status(StatusCode.Initializing, "Connecting…");
            _verify = new PairVerify(creds, _random);
            _creds = creds;
            byte[] m1;
            try
            {
                m1 = _verify.M1();
            }
            catch (Exception e)
            {
                Fail("pair-verify failed: " + e.Message, true);
                return;
            }
            Write(m1);
            After(RequestTimeout, "pair-verify timeout", () =>
            {
                if (_state == State.Verifying) Fail("pair-verify timed out", true);
            });
        }

        private void VerifyFrame(byte type, byte[] payload)
        {
            if (type != FrameType.PvNext)
            {
                Log("ignoring frame type " + type + " during verify");
                return;
            }
            var msg = DecodeAuth(payload);
            if (msg == null)
            {
                Fail("bad pair-verify message", true);
                return;
            }
            int? state = AuthState(msg);
            if (state == 2)
            {
                var verify = _verify;
                InBackground("pair-verify", () => verify.OnM2(msg), Write, OnVerifyM2Failed);
            }
            else if (state == 4)
            {
                try
                {
                    _verify.OnM4(msg);
                }
                catch (PairingException e)
                {
                    Fail(e.Message, false);
                    Status(StatusCode.Compromised, e.Message);
                    return;
                }
                Log("pair-verify done");
                StartSession(_creds);
            }
            else
            {
                Fail("unexpected pair-verify state " + StateText(state), true);
            }
        }

        private void OnVerifyM2Failed(Exception e)
        {
            if (!(e is PairingException))
            {
                Fail("pair-verify failed: " + e.Message, true);
                return;
            }
            string err = e.Message;
            if (err.StartsWith("Pair required", StringComparison.Ordinal) || err == "Apple TV signature invalid")
            {
                // These credentials do not match this Apple TV: retrying cannot help.
                Fail(err, false);
                Status(StatusCode.Compromised, "Pair required");
            }
            else
            {
                Fail(err, true);
            }
        }

        // ------------------------------------------------------------ pair-setup

        private void StartPairing()
        {
            Reset();
            _pairing = true;
            _pinReady = false;
            _pin = "";
            Discover(() =>
            {
                _state = State.Pairing;
                _pairStep = PairStep.M1;
                Status(StatusCode.Initializing, "Pairing… starting");
                Connect(() =>
                {
                    _setup = new PairSetup(_random);
                    SendPairStep(_setup.M1(), PairStep.M1);
                });
            });
        }

        /// <summary>Sends a pair-setup request; its answer is given up on after <see cref="PairingStepTimeout"/>.</summary>
        private void SendPairStep(byte[] request, PairStep step)
        {
            _pairStep = step;
            Write(request);
            After(PairingStepTimeout, "pairing timeout", () =>
            {
                if (_state == State.Pairing && _pairStep == step) PairFail("Pairing failed: timed out");
            });
        }

        private void PairFail(string text)
        {
            EndPairing();
            Fail("pairing: " + text, false);
            Status(StatusCode.Fault, text);
            FallBackLater();
        }

        /// <summary>
        /// A pairing ended without new credentials: if valid ones are saved, reconnect with them
        /// <see cref="PairingFallbackDelay"/> later, leaving the error text readable until then.
        /// The timer belongs to this generation and acts only while nothing else has started;
        /// Pair, Unpair, SetCredentials and Stop cancel it.
        /// </summary>
        private void FallBackLater()
        {
            CancelFallback();
            if (!_running || CurrentCredentials(out _) == null) return;
            Log("reconnecting with the saved credentials in " + (int)PairingFallbackDelay.TotalSeconds + " s");
            _fallback = After(PairingFallbackDelay, "pairing fallback", () =>
            {
                _fallback = null;
                if (_running && _state == State.Idle) ConnectNow();
            });
        }

        private void CancelFallback()
        {
            var fallback = _fallback;
            _fallback = null;
            fallback?.Cancel();
        }

        /// <summary>
        /// A pairing attempt is over (failed, interrupted, abandoned or replaced): forget it, so
        /// the startup connect after a later Start is not skipped and no held PIN carries over.
        /// </summary>
        private void EndPairing()
        {
            _pairing = false;
            _pinReady = false;
            _pin = "";
        }

        /// <summary>The status text for a pairing error: the protocol's own text, else "Pairing failed: …".</summary>
        private static string PairText(Exception e) =>
            e is PairingException ? e.Message : "Pairing failed: " + e.Message;

        private void PairFrame(byte type, byte[] payload)
        {
            if (type != FrameType.PsNext)
            {
                Log("ignoring frame type " + type + " during pairing");
                return;
            }
            var msg = DecodeAuth(payload);
            if (msg == null)
            {
                PairFail("Pairing failed: bad message");
                return;
            }
            var setup = _setup;
            int? state = AuthState(msg);
            if (state == 2)
            {
                try
                {
                    setup.OnM2(msg);
                }
                catch (Exception e)
                {
                    PairFail(PairText(e));
                    return;
                }
                _pairStep = PairStep.Pin;
                Status(StatusCode.Initializing, _nowPlaying
                    ? "Pairing… enter PIN 1 of 2 shown on the TV"
                    : "Pairing… enter the PIN shown on the TV");
                ShowPinNeeded(true);
                After(PinTimeout, "PIN timeout", () =>
                {
                    if (_state == State.Pairing && _pairStep == PairStep.Pin) PairFail("Pairing failed: timed out");
                });
                if (_pinReady) SubmitHeldPin(); // typed before the TV showed it
            }
            else if (state == 4)
            {
                try
                {
                    setup.OnM4(msg);
                }
                catch (Exception e)
                {
                    PairFail(PairText(e));
                    return;
                }
                _pairStep = PairStep.Working;
                InBackground("pairing", () => setup.M5(), m5 => SendPairStep(m5, PairStep.M5), e => PairFail(PairText(e)));
            }
            else if (state == 6)
            {
                _pairStep = PairStep.Working;
                InBackground("pairing", () => setup.OnM6(msg), creds =>
                {
                    Save(creds);
                    Log("paired");
                    if (_nowPlaying)
                    {
                        PairAirPlay(); // step 2 of 2
                        return;
                    }
                    _state = State.Idle;
                    ConnectNow(); // ends the pairing and resets
                }, e => PairFail(PairText(e)));
            }
            else
            {
                PairFail("Pairing failed: unexpected state " + StateText(state));
            }
        }

        private void DoSubmitPin(string pin)
        {
            _pin = pin ?? "";
            _pinReady = true;
            SubmitHeldPin();
        }

        /// <summary>Sends the held PIN once the Apple TV has asked for one.</summary>
        private void SubmitHeldPin()
        {
            if (_state == State.PairingAirPlay)
            {
                SubmitAirPlayPin();
                return;
            }
            if (_state != State.Pairing || _pairStep != PairStep.Pin) return;
            string pin = ParsePin(_pin);
            if (pin == null)
            {
                Log("PIN ignored: enter the 4 digits shown on the TV");
                return;
            }
            _pairStep = PairStep.Working;
            _pin = "";
            ShowPinNeeded(false);
            Status(StatusCode.Initializing, "Pairing… working (about 5 s)");
            var setup = _setup;
            InBackground("pairing", () => setup.M3(pin), m3 => SendPairStep(m3, PairStep.M3), e => PairFail(PairText(e)));
        }

        /// <summary>Four digits, surrounding whitespace allowed; else null.</summary>
        private static string ParsePin(string text)
        {
            string t = (text ?? "").Trim();
            if (t.Length != 4) return null;
            foreach (char c in t)
            {
                if (c < '0' || c > '9') return null;
            }
            return t;
        }
    }
}
