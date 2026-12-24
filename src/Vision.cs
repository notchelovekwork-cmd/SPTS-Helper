using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace SptsHelper {
    public class HpResult {
        public bool Visible;
        public bool CaptureOk;
        public double Pct = 100.0;
        public int BarX, BarY, BarW, BarH;
        public double FillW;
        public int Confidence;
        public bool UsedCache;
        public uint FrameHash;
        public bool IsBlackFrame;
        public string FillHex = "";
        public string TrackHex = "";
        public string Reason = "bar_hidden";
    }

    public class NpcCandidate {
        public int BarX, BarY, BarW, BarH, FillLen, TrackLen, AimX, AimY, Score;
        public double Flatness, Aspect;
        public string ColorType = "";
        public bool Accepted;
        public string RejectReason = "";
    }

    public class NpcScanResult {
        public NpcCandidate Target;
        public List<NpcCandidate> Accepted = new List<NpcCandidate>();
        public List<NpcCandidate> Rejected = new List<NpcCandidate>();
        public List<Rectangle> ExcludedZones = new List<Rectangle>();
        public Rectangle SearchArea;
        public long ElapsedMs;
    }

    public class HealthCheckResult {
        public bool RobloxFound;
        public bool RobloxMinimized;
        public int ClientW, ClientH;
        public double Scale;
        public bool ScaleOk;
        public bool HpBarWorking;
        public string HpDetail = "";
        public bool ControlsReady;
        public string Summary = "";
    }

    // Isolated per-caller GDI capture buffer so Bath HP thread NEVER contends with HTTP Bridge or UI!
    public class HpReaderInstance : IDisposable {
        Bitmap _hpBmp;
        Bitmap _pwBmp;
        byte[] _hpBuf;
        int _hpBufW, _hpBufH, _pwW, _pwH;
        int _hpRelX = -1, _hpRelY = -1, _hpW = 0, _hpH = 0;
        int _hpLastCw = 0, _hpLastCh = 0;
        double _hpLastScale = 0;

        public void ResetCache() { _hpRelX = -1; _hpRelY = -1; _hpW = 0; _hpH = 0; }

        public bool CaptureRegion(WinInfo win, int relX, int relY, int rw, int rh, Bitmap dstBmp) {
            if (!win.Found || win.IsMinimized || Native.IsIconic(win.Hwnd)) return false;
            if (win.IsForeground) {
                try {
                    using (Graphics g = Graphics.FromImage(dstBmp)) {
                        g.CopyFromScreen(win.ClientX + relX, win.ClientY + relY, 0, 0, new Size(rw, rh));
                    }
                    return true;
                } catch { return false; }
            }
            try {
                Native.RECT wr;
                if (!Native.GetWindowRect(win.Hwnd, out wr)) return false;
                int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
                if (ww < 100 || wh < 100) return false;
                if (_pwBmp == null || _pwW != ww || _pwH != wh) {
                    if (_pwBmp != null) _pwBmp.Dispose();
                    _pwBmp = new Bitmap(ww, wh, PixelFormat.Format32bppArgb);
                    _pwW = ww; _pwH = wh;
                }
                bool ok;
                using (Graphics pg = Graphics.FromImage(_pwBmp)) {
                    IntPtr hdc = pg.GetHdc();
                    try { ok = Native.PrintWindow(win.Hwnd, hdc, 2); } // PW_RENDERFULLCONTENT
                    finally { pg.ReleaseHdc(hdc); }
                }
                if (!ok) return false;
                int offX = Math.Max(0, win.ClientX - wr.Left);
                int offY = Math.Max(0, win.ClientY - wr.Top);
                using (Graphics dg = Graphics.FromImage(dstBmp)) {
                    dg.DrawImage(_pwBmp, new Rectangle(0, 0, rw, rh), new Rectangle(offX + relX, offY + relY, rw, rh), GraphicsUnit.Pixel);
                }
                return true;
            } catch { return false; }
        }

        public HpResult MeasureHp(WinInfo win, bool forceScan) {
            if (!win.Found) return new HpResult { Visible = false, CaptureOk = false, Pct = 100.0, Reason = "no_roblox" };
            if (win.IsMinimized || Native.IsIconic(win.Hwnd)) return new HpResult { Visible = false, CaptureOk = false, Pct = 100.0, Reason = "minimized" };

            if (win.ClientW != _hpLastCw || win.ClientH != _hpLastCh || Math.Abs(win.Scale - _hpLastScale) > 0.01) {
                ResetCache(); _hpLastCw = win.ClientW; _hpLastCh = win.ClientH; _hpLastScale = win.Scale;
            }
            double scale = win.Scale;
            int relX = Math.Max(0, win.ClientW - Math.Max((int)(200 * scale), Math.Min((int)(460 * scale), (int)(win.ClientW * 0.25))));
            int rw = Math.Max(10, win.ClientW - relX);
            int rh = Math.Max(10, Math.Min(win.ClientH, Math.Max((int)(85 * scale), Math.Min((int)(180 * scale), (int)(win.ClientH * 0.16)))));

            if (_hpBmp == null || _hpBufW != rw || _hpBufH != rh) {
                if (_hpBmp != null) _hpBmp.Dispose();
                _hpBmp = new Bitmap(rw, rh, PixelFormat.Format32bppArgb);
                _hpBufW = rw; _hpBufH = rh;
                _hpBuf = new byte[rw * 4 * rh];
            }
            if (!CaptureRegion(win, relX, 0, rw, rh, _hpBmp)) {
                return new HpResult { Visible = false, CaptureOk = false, Pct = 100.0, Reason = "capture_fail" };
            }

            BitmapData bd = _hpBmp.LockBits(new Rectangle(0, 0, rw, rh), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                int bytes = bd.Stride * rh;
                if (_hpBuf.Length < bytes) _hpBuf = new byte[bytes];
                Marshal.Copy(bd.Scan0, _hpBuf, 0, bytes);

                // Compute fast frame hash & black-frame check (catches stalled/black PrintWindow!)
                uint hash = 2166136261u;
                int nonBlack = 0, sampleTot = 0;
                for (int y = 4; y < rh - 4; y += 6) {
                    int ro = y * bd.Stride;
                    for (int x = 4; x < rw - 4; x += 8) {
                        int idx = ro + x * 4;
                        byte b = _hpBuf[idx], g = _hpBuf[idx + 1], r = _hpBuf[idx + 2];
                        sampleTot++;
                        if (r > 12 || g > 12 || b > 12) nonBlack++;
                        hash = (hash ^ r) * 16777619u;
                        hash = (hash ^ g) * 16777619u;
                        hash = (hash ^ b) * 16777619u;
                    }
                }
                bool isBlack = (sampleTot > 0 && nonBlack < Math.Max(3, sampleTot / 25));
                if (isBlack) {
                    return new HpResult { Visible = false, CaptureOk = false, IsBlackFrame = true, FrameHash = hash, Pct = 100.0, Reason = "black_frame" };
                }

                HpResult res = VisionEngine.MeasureHpFromBitmap(_hpBuf, bd.Stride, rw, rh, relX, 0, scale, forceScan, ref _hpRelX, ref _hpRelY, ref _hpW, ref _hpH);
                res.CaptureOk = true;
                res.FrameHash = hash;
                return res;
            } finally {
                _hpBmp.UnlockBits(bd);
            }
        }

        public void Dispose() {
            if (_hpBmp != null) { _hpBmp.Dispose(); _hpBmp = null; }
            if (_pwBmp != null) { _pwBmp.Dispose(); _pwBmp = null; }
        }
    }

    public static class VisionEngine {
        static readonly object _sharedLock = new object();
        static readonly HpReaderInstance _sharedReader = new HpReaderInstance();

        public static HpResult MeasureHpShared(WinInfo win, bool forceScan) {
            lock (_sharedLock) { return _sharedReader.MeasureHp(win, forceScan); }
        }

        public static bool CaptureClientRegionShared(WinInfo win, int relX, int relY, int rw, int rh, Bitmap dstBmp) {
            lock (_sharedLock) { return _sharedReader.CaptureRegion(win, relX, relY, rw, rh, dstBmp); }
        }

        static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v) {
            double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
            double max = rd > gd ? (rd > bd ? rd : bd) : (gd > bd ? gd : bd);
            double min = rd < gd ? (rd < bd ? rd : bd) : (gd < bd ? gd : bd);
            double d = max - min;
            v = max;
            s = max <= 0.0001 ? 0.0 : d / max;
            if (d <= 0.0001) { h = 0.0; return; }
            if (max == rd) h = 60.0 * (((gd - bd) / d) % 6.0);
            else if (max == gd) h = 60.0 * (((bd - rd) / d) + 2.0);
            else h = 60.0 * (((rd - gd) / d) + 4.0);
            if (h < 0.0) h += 360.0;
        }

        static double Luma(byte r, byte g, byte b) { return 0.299 * r + 0.587 * g + 0.114 * b; }
        static string ToHex(byte r, byte g, byte b) { return string.Format("#{0:X2}{1:X2}{2:X2}", r, g, b); }

        static bool IsHpFillColor(byte r, byte g, byte b) {
            double h, s, v;
            RgbToHsv(r, g, b, out h, out s, out v);
            if (h >= 25.0 && h <= 160.0) return (v >= 0.48 && s >= 0.46);
            if (h < 25.0 || h >= 340.0)  return (v >= 0.62 && s >= 0.65);
            return false;
        }

        static bool IsHpTrackColor(byte r, byte g, byte b) {
            int maxC = Math.Max(r, Math.Max(g, b));
            int minC = Math.Min(r, Math.Min(g, b));
            if (maxC < 45 || maxC > 195 || minC < 26) return false;
            double s = (maxC - minC) / (double)maxC;
            return (s <= 0.68 || (maxC - minC) <= 115);
        }

        static bool IsBorderPixel(byte bR, byte bG, byte bB, byte inR, byte inG, byte inB, byte outR, byte outG, byte outB, bool hasOut) {
            double bL = Luma(bR, bG, bB), iL = Luma(inR, inG, inB);
            double distIn = Math.Abs(bR - inR) + Math.Abs(bG - inG) + Math.Abs(bB - inB);
            if (iL < bL + 22.0 && distIn < 85.0) return false;
            if (hasOut) {
                double oL = Luma(outR, outG, outB);
                if (oL >= 55.0) { if (bL > oL * 0.66 + 12.0) return false; }
                else { if (bL > 42.0) return false; }
            }
            return true;
        }

        static HpResult ValidateHpCandidate(byte[] buf, int stride, int w, int h, int originX, int originY, int xL, int xR, int yT, int yB, double scale) {
            int innerW = xR - xL + 1, innerH = yB - yT + 1;
            if (innerW < 60 || innerH < 8) return null;
            double aspect = innerW / (double)innerH;
            if (aspect < 5.0 || aspect > 12.5) return null;

            int bOff = Math.Max(2, (int)Math.Round(2 * scale));
            int bgOff = Math.Max(5, (int)Math.Round(5 * scale));
            if (yT - bOff < 0 || yB + bOff >= h || xL - bOff < 0 || xR + bOff >= w) return null;

            bool hasTopBg = (yT - bgOff >= 0), hasBotBg = (yB + bgOff < h);
            bool hasLeftBg = (xL - bgOff >= 0), hasRightBg = (xR + bgOff < w);

            int topOk = 0, botOk = 0, topTotal = 0, botTotal = 0;
            for (int s = 0; s < 9; s++) {
                int sx = xL + 4 + (int)((innerW - 9) * (s / 8.0));
                if (sx < xL || sx > xR) continue;
                int iTopB = (yT - bOff) * stride + sx * 4, iTopIn = (yT + 2) * stride + sx * 4;
                int iTopBg = hasTopBg ? (yT - bgOff) * stride + sx * 4 : iTopB;
                topTotal++;
                if (IsBorderPixel(buf[iTopB + 2], buf[iTopB + 1], buf[iTopB], buf[iTopIn + 2], buf[iTopIn + 1], buf[iTopIn], buf[iTopBg + 2], buf[iTopBg + 1], buf[iTopBg], hasTopBg)) topOk++;

                int iBotB = (yB + bOff) * stride + sx * 4, iBotIn = (yB - 2) * stride + sx * 4;
                int iBotBg = hasBotBg ? (yB + bgOff) * stride + sx * 4 : iBotB;
                botTotal++;
                if (IsBorderPixel(buf[iBotB + 2], buf[iBotB + 1], buf[iBotB], buf[iBotIn + 2], buf[iBotIn + 1], buf[iBotIn], buf[iBotBg + 2], buf[iBotBg + 1], buf[iBotBg], hasBotBg)) botOk++;
            }
            if (topOk < (int)Math.Ceiling(topTotal * 0.78) || botOk < (int)Math.Ceiling(botTotal * 0.78)) return null;

            int lrOk = 0;
            int[] ys = new int[] { yT + innerH / 4, yT + innerH / 2, yB - innerH / 4 };
            for (int k = 0; k < 3; k++) {
                int sy = ys[k];
                int iLB = sy * stride + (xL - bOff) * 4, iLIn = sy * stride + (xL + 2) * 4;
                int iLBg = hasLeftBg ? sy * stride + (xL - bgOff) * 4 : iLB;
                if (IsBorderPixel(buf[iLB + 2], buf[iLB + 1], buf[iLB], buf[iLIn + 2], buf[iLIn + 1], buf[iLIn], buf[iLBg + 2], buf[iLBg + 1], buf[iLBg], hasLeftBg)) lrOk++;

                int iRB = sy * stride + (xR + bOff) * 4, iRIn = sy * stride + (xR - 2) * 4;
                int iRBg = hasRightBg ? sy * stride + (xR + bgOff) * 4 : iRB;
                if (IsBorderPixel(buf[iRB + 2], buf[iRB + 1], buf[iRB], buf[iRIn + 2], buf[iRIn + 1], buf[iRIn], buf[iRBg + 2], buf[iRBg + 1], buf[iRBg], hasRightBg)) lrOk++;
            }
            if (lrOk < 5) return null;

            // Red-flash-proof 2-color sub-pixel boundary solver
            if (innerW >= 40) {
                int yS = yT + Math.Max(2, innerH / 4), yE = yB - Math.Max(2, innerH / 4);
                if (yE < yS) { yS = (yT + yB) / 2; yE = yS; }
                int mOff = ((yS + yE) / 2) * stride;
                int iL = mOff + (xL + 3) * 4, iR = mOff + (xR - 3) * 4;
                double lR = buf[iL + 2], lG = buf[iL + 1], lB = buf[iL];
                double rR = buf[iR + 2], rG = buf[iR + 1], rB = buf[iR];
                if ((Math.Abs(lR - rR) + Math.Abs(lG - rG) + Math.Abs(lB - rB)) >= 42.0) {
                    double vx = rR - lR, vy = rG - lG, vz = rB - lB, vLen2 = vx * vx + vy * vy + vz * vz;
                    List<double> projFills = new List<double>();
                    bool monotonicOk = true;
                    double maxRDiff = 0.0;
                    for (int ry = yS; ry <= yE; ry++) {
                        int rOff = ry * stride, lastFillIdx = xL - 1, viol = 0, pN = 0;
                        bool seenRight = false, hasPr = false;
                        double pSum = 0.0, edgeFrac = 0.0;
                        byte prR = 0, prG = 0, prB = 0;
                        for (int x = xL; x <= xR; x++) {
                            int idx = rOff + x * 4;
                            byte B = buf[idx], G = buf[idx + 1], R = buf[idx + 2];
                            double dL = (R - lR) * (R - lR) + (G - lG) * (G - lG) + (B - lB) * (B - lB);
                            double dR = (R - rR) * (R - rR) + (G - rG) * (G - rG) + (B - rB) * (B - rB);
                            if (dL <= dR) {
                                if (!seenRight) lastFillIdx = x; else if (x < xR) viol++;
                            } else {
                                if (!seenRight && x > xL && vLen2 > 400.0) {
                                    int ip = rOff + (x - 1) * 4;
                                    double tPrev = ((buf[ip + 2] - lR) * vx + (buf[ip + 1] - lG) * vy + (buf[ip] - lB) * vz) / vLen2;
                                    double tCurr = ((R - lR) * vx + (G - lG) * vy + (B - lB) * vz) / vLen2;
                                    if (tCurr > tPrev + 0.01) {
                                        double f = (0.5 - tPrev) / (tCurr - tPrev);
                                        if (f < 0.0) f = 0.0; if (f > 1.0) f = 1.0;
                                        edgeFrac = f - 1.0;
                                    }
                                }
                                seenRight = true;
                                if (hasPr) { pSum += Math.Abs(R - prR) + Math.Abs(G - prG) + Math.Abs(B - prB); pN++; }
                                prR = R; prG = G; prB = B; hasPr = true;
                            }
                        }
                        if (viol > 3) { monotonicOk = false; break; }
                        if (pN > 4) { double avgD = pSum / pN; if (avgD > maxRDiff) maxRDiff = avgD; if (avgD > 10.5) { monotonicOk = false; break; } }
                        projFills.Add(Math.Max(0.0, (lastFillIdx - xL + 1) + edgeFrac));
                    }
                    double lSat = Math.Max(lR, Math.Max(lG, lB)) - Math.Min(lR, Math.Min(lG, lB));
                    double lLum = Luma((byte)lR, (byte)lG, (byte)lB), rLum = Luma((byte)rR, (byte)rG, (byte)rB);
                    if (monotonicOk && projFills.Count > 0 && (lSat >= 35.0 || lLum > rLum + 25.0) && (lLum > rLum - 25.0 || lG > rG + 30.0)) {
                        projFills.Sort();
                        double medF = projFills[projFills.Count / 2];
                        int conf2 = 55 + (int)Math.Round(15.0 * (topOk / (double)topTotal)) + (int)Math.Round(15.0 * (botOk / (double)botTotal)) + (int)Math.Round(10.0 * (lrOk / 6.0));
                        if (maxRDiff <= 4.0) conf2 += 5;
                        double pct2 = Math.Max(0.0, Math.Min(100.0, Math.Round((medF / innerW) * 100.0, 1)));
                        return new HpResult {
                            Visible = true, Pct = pct2, BarX = originX + xL, BarY = originY + yT, BarW = innerW, BarH = innerH,
                            FillW = Math.Round(medF, 2), Confidence = Math.Min(100, conf2),
                            FillHex = ToHex((byte)lR, (byte)lG, (byte)lB), TrackHex = ToHex((byte)rR, (byte)rG, (byte)rB), Reason = "ok_2col"
                        };
                    }
                }
            }

            // Standard HSV fill + track solver
            int yStart = yT + Math.Max(2, innerH / 4), yEnd = yB - Math.Max(2, innerH / 4);
            if (yEnd < yStart) { yStart = (yT + yB) / 2; yEnd = yStart; }
            List<double> rowFills = new List<double>();
            byte sampleFillR = 0, sampleFillG = 0, sampleFillB = 0; bool gotFill = false;
            byte sampleTrkR = 0, sampleTrkG = 0, sampleTrkB = 0; bool gotTrk = false;
            double maxTrackDiff = 0.0;

            for (int ry = yStart; ry <= yEnd; ry++) {
                int rOff = ry * stride, fillCount = 0, violations = 0, emptyCount = 0, trkDiffN = 0, edgeX = -1;
                bool inEmpty = false, hasPrevTrk = false;
                double trkDiffSum = 0.0; byte pR = 0, pG = 0, pB = 0;
                for (int x = xL; x <= xR; x++) {
                    int idx = rOff + x * 4; byte B = buf[idx], G = buf[idx + 1], R = buf[idx + 2];
                    bool isFill = IsHpFillColor(R, G, B);
                    bool isTrk = !isFill && IsHpTrackColor(R, G, B);
                    if (isFill) {
                        if (!inEmpty) { fillCount++; edgeX = x; if (!gotFill && fillCount >= 2) { sampleFillR = R; sampleFillG = G; sampleFillB = B; gotFill = true; } }
                        else violations++;
                    } else if (isTrk) {
                        inEmpty = true; emptyCount++;
                        if (!gotTrk && emptyCount >= 3) { sampleTrkR = R; sampleTrkG = G; sampleTrkB = B; gotTrk = true; }
                        if (hasPrevTrk) { trkDiffSum += Math.Abs(R - pR) + Math.Abs(G - pG) + Math.Abs(B - pB); trkDiffN++; }
                        pR = R; pG = G; pB = B; hasPrevTrk = true;
                    } else { if (x != xL && x != xR) violations++; }
                }
                if (violations > 3) return null;
                if (trkDiffN > 4) { double avgTrkDiff = trkDiffSum / trkDiffN; if (avgTrkDiff > maxTrackDiff) maxTrackDiff = avgTrkDiff; if (avgTrkDiff > 10.5) return null; }
                double fillW = fillCount;
                if (fillCount > 0 && edgeX >= xL && edgeX < xR && gotTrk && gotFill) {
                    int iEdge = rOff + edgeX * 4, iPrev = rOff + Math.Max(xL, edgeX - 1) * 4, iNext = rOff + Math.Min(xR, edgeX + 1) * 4;
                    double dx = buf[iPrev + 2] - buf[iNext + 2], dy = buf[iPrev + 1] - buf[iNext + 1], dz = buf[iPrev] - buf[iNext];
                    double denom = dx * dx + dy * dy + dz * dz;
                    if (denom > 900.0 && fillCount >= 2) {
                        double t = ((buf[iEdge + 2] - buf[iNext + 2]) * dx + (buf[iEdge + 1] - buf[iNext + 1]) * dy + (buf[iEdge] - buf[iNext]) * dz) / denom;
                        fillW = (fillCount - 1) + Math.Max(0.0, Math.Min(1.0, t));
                    }
                }
                rowFills.Add(fillW);
            }

            if (rowFills.Count == 0) return null;
            rowFills.Sort();
            double medianFill = rowFills[rowFills.Count / 2];
            if (medianFill < 1.5) {
                if (!gotTrk) return null;
                double trkLuma = Luma(sampleTrkR, sampleTrkG, sampleTrkB);
                if (trkLuma < 60.0 || trkLuma > 155.0 || maxTrackDiff > 4.0) return null;
                int iB = (yT - bOff) * stride + (xL + innerW / 2) * 4;
                if (trkLuma - Luma(buf[iB + 2], buf[iB + 1], buf[iB]) < 36.0) return null;
            }
            int conf = 50 + (int)Math.Round(15.0 * (topOk / (double)topTotal)) + (int)Math.Round(15.0 * (botOk / (double)botTotal)) + (int)Math.Round(10.0 * (lrOk / 6.0));
            if (maxTrackDiff <= 3.0) conf += 10; else if (maxTrackDiff <= 6.0) conf += 5;
            double pct = Math.Max(0.0, Math.Min(100.0, Math.Round((medianFill / innerW) * 100.0, 1)));
            return new HpResult {
                Visible = true, Pct = pct, BarX = originX + xL, BarY = originY + yT, BarW = innerW, BarH = innerH,
                FillW = Math.Round(medianFill, 2), Confidence = Math.Min(100, conf),
                FillHex = gotFill ? ToHex(sampleFillR, sampleFillG, sampleFillB) : "",
                TrackHex = gotTrk ? ToHex(sampleTrkR, sampleTrkG, sampleTrkB) : "", Reason = "ok"
            };
        }

        public static HpResult MeasureHpFromBitmap(byte[] buf, int stride, int w, int h, int originX, int originY, double scale, bool forceScan, ref int hpRelX, ref int hpRelY, ref int hpW, ref int hpH) {
            if (!forceScan && hpW > 0 && hpH > 0) {
                int cxL = hpRelX - originX, cyT = hpRelY - originY;
                if (cxL >= 3 && cyT >= 3 && cxL + hpW <= w - 4 && cyT + hpH <= h - 4) {
                    HpResult cached = ValidateHpCandidate(buf, stride, w, h, originX, originY, cxL, cxL + hpW - 1, cyT, cyT + hpH - 1, scale);
                    if (cached != null) { cached.UsedCache = true; return cached; }
                }
            }
            int bMin = Math.Max(2, (int)Math.Round(2 * scale));
            int minW = Math.Max(70, (int)Math.Round(88 * scale)), maxW = Math.Min(w - 8, (int)Math.Round(260 * scale));
            int minH = Math.Max(8, (int)Math.Round(9 * scale)), maxH = Math.Min(h - 8, (int)Math.Round(30 * scale));
            HpResult best = null;

            for (int y = bMin + 2; y < h - bMin - 4; y += 2) {
                int row = y * stride, x = bMin + 1;
                while (x < w - bMin - minW) {
                    int i0 = row + x * 4;
                    bool f0 = IsHpFillColor(buf[i0 + 2], buf[i0 + 1], buf[i0]);
                    if (!f0 && !IsHpTrackColor(buf[i0 + 2], buf[i0 + 1], buf[i0])) { x++; continue; }
                    int runStart = x, gap = 0, lastValid = x;
                    while (x < w - bMin - 1) {
                        int idx = row + x * 4;
                        if (IsHpFillColor(buf[idx + 2], buf[idx + 1], buf[idx]) || IsHpTrackColor(buf[idx + 2], buf[idx + 1], buf[idx])) { lastValid = x; gap = 0; }
                        else if (++gap > 2) break;
                        x++;
                    }
                    int runEnd = lastValid, runW = runEnd - runStart + 1;
                    if (runW < minW || runW > maxW) continue;
                    int probeX = runStart + (runW * 3) / 4, yT = y, yB = y;
                    while (yT > bMin) { int ii = (yT - 1) * stride + probeX * 4; if (IsHpFillColor(buf[ii + 2], buf[ii + 1], buf[ii]) || IsHpTrackColor(buf[ii + 2], buf[ii + 1], buf[ii])) yT--; else break; }
                    while (yB < h - bMin - 1) { int ii = (yB + 1) * stride + probeX * 4; if (IsHpFillColor(buf[ii + 2], buf[ii + 1], buf[ii]) || IsHpTrackColor(buf[ii + 2], buf[ii + 1], buf[ii])) yB++; else break; }
                    int innerH = yB - yT + 1;
                    if (innerH < minH || innerH > maxH) continue;
                    double aspect = runW / (double)innerH;
                    if (aspect < 5.0 || aspect > 12.5) continue;
                    HpResult cand = ValidateHpCandidate(buf, stride, w, h, originX, originY, runStart, runEnd, yT, yB, scale);
                    if (cand != null && (best == null || cand.Confidence > best.Confidence)) best = cand;
                }
            }
            if (best != null) { hpRelX = best.BarX; hpRelY = best.BarY; hpW = best.BarW; hpH = best.BarH; best.UsedCache = false; return best; }
            return new HpResult { Visible = false, Pct = 100.0, Reason = "bar_hidden" };
        }

        // ---------- Multi-Stage NPC Overhead Health-Bar Detector ----------
        static int ClassifyNpcFill(byte r, byte g, byte b) {
            if (g >= 180 && r <= 120 && b <= 135 && (g - r) >= 75 && (g - b) >= 90) return 1;
            if (r >= 205 && g >= 100 && b <= 80 && (r - b) >= 140 && r >= g - 20) return 2;
            if (r >= 195 && g <= 85 && b <= 85 && (r - g) >= 115 && (r - b) >= 115) return 3;
            return 0;
        }
        static bool IsNpcTrackColor(byte r, byte g, byte b) {
            int maxC = Math.Max(r, Math.Max(g, b)), minC = Math.Min(r, Math.Min(g, b));
            return (maxC >= 20 && maxC <= 145 && (maxC - minC) <= 28);
        }
        static bool IsNearBrightTextStroke(byte[] buf, int stride, int w, int h, int xL, int xR, int yT, int yB) {
            int whiteHits = 0, sx0 = Math.Max(0, xL - 10), sx1 = Math.Min(w - 1, xR + 10), row = ((yT + yB) / 2) * stride;
            for (int x = sx0; x <= sx1; x++) {
                if (x >= xL && x <= xR) continue;
                int idx = row + x * 4;
                if (buf[idx] > 235 && buf[idx + 1] > 235 && buf[idx + 2] > 235) whiteHits++;
            }
            return whiteHits >= 5;
        }

        public static List<Rectangle> BuildExcludedZones(int clientW, int clientH, int clientX, int clientY, Rectangle panelRect, double scale) {
            var zones = new List<Rectangle> {
                new Rectangle(0, 0, clientW, Math.Max((int)(68 * scale), (int)(clientH * 0.095))),
                new Rectangle(0, clientH - Math.Max((int)(96 * scale), (int)(clientH * 0.135)), clientW, Math.Max((int)(96 * scale), (int)(clientH * 0.135))),
                new Rectangle(clientW - Math.Max((int)(215 * scale), (int)(clientW * 0.165)), (int)(clientH * 0.36), Math.Max((int)(215 * scale), (int)(clientW * 0.165)), clientH - (int)(clientH * 0.36)),
                new Rectangle(clientW - Math.Max((int)(245 * scale), (int)(clientW * 0.185)), (int)(clientH * 0.37), Math.Max((int)(245 * scale), (int)(clientW * 0.185)), (int)(clientH * 0.14))
            };
            if (!panelRect.IsEmpty) {
                Rectangle pr = new Rectangle(panelRect.X - clientX - 10, panelRect.Y - clientY - 10, panelRect.Width + 20, panelRect.Height + 20);
                pr.Intersect(new Rectangle(0, 0, clientW, clientH));
                if (pr.Width > 0 && pr.Height > 0) zones.Add(pr);
            }
            return zones;
        }

        static bool InExcluded(List<Rectangle> zones, int x, int y) {
            for (int i = 0; i < zones.Count; i++) if (zones[i].Contains(x, y)) return true;
            return false;
        }

        public static NpcScanResult ScanNpcLive(WinInfo win, Rectangle panelRect, int offsetY, int minScore, int lastTargetX, int lastTargetY) {
            var empty = new NpcScanResult();
            if (!win.Found || win.IsMinimized || !win.IsForeground) return empty;
            var zones = BuildExcludedZones(win.ClientW, win.ClientH, win.ClientX, win.ClientY, panelRect, win.Scale);
            using (Bitmap bmp = new Bitmap(win.ClientW, win.ClientH, PixelFormat.Format32bppArgb)) {
                try {
                    using (Graphics g = Graphics.FromImage(bmp)) { g.CopyFromScreen(win.ClientX, win.ClientY, 0, 0, new Size(win.ClientW, win.ClientH)); }
                } catch { return empty; }
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, win.ClientW, win.ClientH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try {
                    byte[] buf = new byte[bd.Stride * win.ClientH];
                    Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                    return ScanNpcFromBuffer(buf, bd.Stride, win.ClientW, win.ClientH, zones, win.Scale, offsetY, minScore, lastTargetX, lastTargetY);
                } finally { bmp.UnlockBits(bd); }
            }
        }

        static NpcScanResult ScanNpcFromBuffer(byte[] buf, int stride, int cw, int ch, List<Rectangle> zones, double scale, int offsetY, int minScore, int lastTargetX, int lastTargetY) {
            Stopwatch sw = Stopwatch.StartNew();
            NpcScanResult result = new NpcScanResult { ExcludedZones = zones };
            int topY = Math.Max((int)(68 * scale), (int)(ch * 0.095));
            int botY = ch - Math.Max((int)(96 * scale), (int)(ch * 0.135));
            result.SearchArea = new Rectangle(0, topY, cw, Math.Max(0, botY - topY));

            int minFill = Math.Max(4, (int)Math.Round(4 * scale)), maxFill = (int)Math.Round(135 * scale);
            int minBarH = Math.Max(2, (int)Math.Round(2 * scale)), maxBarH = (int)Math.Round(17 * scale);
            int minTotal = Math.Max(24, (int)Math.Round(24 * scale)), maxTotal = (int)Math.Round(155 * scale);
            List<Rectangle> seen = new List<Rectangle>();

            int fMinW = Math.Max(28, (int)Math.Round(32 * scale)), fMaxW = (int)Math.Round(110 * scale);
            int fMinGap = Math.Max(4, (int)Math.Round(5 * scale)), fMaxGap = Math.Max(12, (int)Math.Round(13 * scale));

            for (int y = topY + 2; y < botY - fMaxGap - 2; y++) {
                int row = y * stride, x = 6;
                while (x < cw - fMinW - 4) {
                    if (InExcluded(zones, x, y)) { x += 4; continue; }
                    int idx = row + x * 4, ct = ClassifyNpcFill(buf[idx + 2], buf[idx + 1], buf[idx]);
                    if (ct == 0) { x++; continue; }
                    int sX = x;
                    while (x < cw - 4) { int i2 = row + x * 4; if (ClassifyNpcFill(buf[i2 + 2], buf[i2 + 1], buf[i2]) == ct) x++; else break; }
                    int eX = x - 1, len = eX - sX + 1;
                    if (len < fMinW || len > fMaxW || InExcluded(zones, eX, y)) continue;
                    int midX = (sX + eX) / 2, thickDown = 1;
                    while (thickDown <= 4 && (y + thickDown) < ch) { int idw = (y + thickDown) * stride + midX * 4; if (ClassifyNpcFill(buf[idw + 2], buf[idw + 1], buf[idw]) == ct) thickDown++; else break; }
                    if (thickDown > 2) continue;

                    int foundYB = -1, bestBotMatch = 0;
                    for (int dy = fMinGap; dy <= fMaxGap; dy++) {
                        int cy = y + dy; if (cy >= botY) break;
                        int cRow = cy * stride, match = 0, total = 0;
                        for (int sx = sX + 2; sx <= eX - 2; sx += 2) { total++; int ic = cRow + sx * 4; if (ClassifyNpcFill(buf[ic + 2], buf[ic + 1], buf[ic]) == ct) match++; }
                        if (total >= 8 && match >= (int)(total * 0.78) && match > bestBotMatch && cy + 2 < ch) {
                            int ib = (cy + 2) * stride + midX * 4;
                            if (ClassifyNpcFill(buf[ib + 2], buf[ib + 1], buf[ib]) != ct) { bestBotMatch = match; foundYB = cy; }
                        }
                    }
                    if (foundYB < 0) continue;

                    int gapRows = 0, fillRows = 0;
                    for (int iy = y + 2; iy <= foundYB - 2; iy++) {
                        int iRow = iy * stride, cFill = 0, cDark = 0, cTot = 0;
                        for (int sx = sX + 3; sx <= eX - 3; sx += 3) {
                            cTot++; int ii = iRow + sx * 4;
                            if (ClassifyNpcFill(buf[ii + 2], buf[ii + 1], buf[ii]) == ct) cFill++;
                            else { int mx = Math.Max(buf[ii + 2], Math.Max(buf[ii + 1], buf[ii])), mn = Math.Min(buf[ii + 2], Math.Min(buf[ii + 1], buf[ii])); if (mx <= 165 && (mx - mn) <= 65) cDark++; }
                        }
                        if (cDark >= (cTot / 2)) gapRows++;
                        if (cFill >= (cTot * 3) / 4) fillRows++;
                    }
                    if (gapRows < 1) continue;

                    int rightHits = 0, leftHits = 0, sideTot = 0;
                    for (int iy = y + 1; iy <= foundYB - 1; iy++) {
                        sideTot++; int iRow = iy * stride; bool rHit = false, lHit = false;
                        for (int ox = 0; ox <= 3; ox++) { int rx = eX + ox; if (rx < cw && ClassifyNpcFill(buf[iRow + rx * 4 + 2], buf[iRow + rx * 4 + 1], buf[iRow + rx * 4]) == ct) { rHit = true; break; } }
                        for (int ox = -3; ox <= 0; ox++) { int lx = sX + ox; if (lx >= 0 && ClassifyNpcFill(buf[iRow + lx * 4 + 2], buf[iRow + lx * 4 + 1], buf[iRow + lx * 4]) == ct) { lHit = true; break; } }
                        if (rHit) rightHits++; if (lHit) leftHits++;
                    }
                    if (!(sideTot > 0 && (rightHits >= (sideTot * 2) / 3 || leftHits >= (sideTot * 2) / 3))) continue;

                    int frameX = Math.Max(0, sX - 1), frameW = Math.Min(cw - frameX, len + 4), frameH = (foundYB - y) + 1;
                    bool dupF = false;
                    for (int si = 0; si < seen.Count; si++) if (seen[si].IntersectsWith(new Rectangle(frameX, y, frameW, frameH))) { dupF = true; break; }
                    if (dupF) continue;
                    seen.Add(new Rectangle(Math.Max(0, frameX - 4), Math.Max(0, y - 2), frameW + 8, frameH + 4));

                    int midY = (y + foundYB) / 2, fScore = 105;
                    if (rightHits >= (sideTot * 2) / 3 && leftHits >= (sideTot * 2) / 3) fScore += 10;
                    if (fillRows >= 1) fScore += 5;
                    if (frameW >= (int)(40 * scale) && frameW <= (int)(62 * scale) && frameH >= (int)(6 * scale) && frameH <= (int)(11 * scale)) fScore += 5;
                    int fAimX = frameX + frameW / 2, fAimY = Math.Max(10, Math.Min(ch - 10, midY + offsetY));
                    if (lastTargetX >= 0 && lastTargetY >= 0 && (Math.Abs(fAimX - lastTargetX) + Math.Abs(fAimY - lastTargetY)) <= 90) fScore += 12;

                    var fc = new NpcCandidate {
                        BarX = frameX, BarY = y, BarW = frameW, BarH = frameH, AimX = fAimX, AimY = fAimY, Score = fScore,
                        Aspect = Math.Round(frameW / (double)frameH, 2), ColorType = (ct == 1 ? "green" : (ct == 2 ? "yellow" : "red")), Accepted = (fScore >= minScore)
                    };
                    if (fc.Accepted) result.Accepted.Add(fc); else { fc.RejectReason = "sc=" + fScore; result.Rejected.Add(fc); }
                }
            }

            // Stage 1 fallback
            for (int y = topY + 4; y < botY - 4; y += 2) {
                int row = y * stride, x = 6;
                while (x < cw - 6) {
                    if (InExcluded(zones, x, y)) { x += 4; continue; }
                    int idx = row + x * 4, ct = ClassifyNpcFill(buf[idx + 2], buf[idx + 1], buf[idx]);
                    if (ct == 0) { x++; continue; }
                    int fillStart = x; byte refR = buf[idx + 2], refG = buf[idx + 1], refB = buf[idx];
                    while (x < cw - 6) { int i2 = row + x * 4; if (ClassifyNpcFill(buf[i2 + 2], buf[i2 + 1], buf[i2]) == ct) x++; else break; }
                    int fillEnd = x - 1, fillLen = fillEnd - fillStart + 1;
                    if (fillLen < minFill || fillLen > maxFill || InExcluded(zones, fillEnd, y)) continue;
                    bool dup = false;
                    for (int si = 0; si < seen.Count; si++) if (seen[si].Contains((fillStart + fillEnd) / 2, y)) { dup = true; break; }
                    if (dup) continue;
                    int midFillX = (fillStart + fillEnd) / 2, yT = y, yB = y;
                    while (yT > Math.Max(topY, y - maxBarH - 2)) { int iu = (yT - 1) * stride + midFillX * 4; if (ClassifyNpcFill(buf[iu + 2], buf[iu + 1], buf[iu]) == ct && Math.Abs(buf[iu + 2] - refR) <= 45) yT--; else break; }
                    while (yB < Math.Min(botY - 1, y + maxBarH + 2)) { int idn = (yB + 1) * stride + midFillX * 4; if (ClassifyNpcFill(buf[idn + 2], buf[idn + 1], buf[idn]) == ct && Math.Abs(buf[idn + 2] - refR) <= 45) yB++; else break; }
                    int barH = yB - yT + 1;
                    seen.Add(new Rectangle(Math.Max(0, fillStart - 4), Math.Max(0, yT - 2), fillLen + 8, barH + 4));
                    var cand = new NpcCandidate { BarX = fillStart, BarY = yT, BarW = fillLen, BarH = barH, FillLen = fillLen, ColorType = (ct == 1 ? "green" : (ct == 2 ? "yellow" : "red")) };
                    if (barH < minBarH || barH > maxBarH) { cand.RejectReason = "h=" + barH; result.Rejected.Add(cand); continue; }
                    int yMid = (yT + yB) / 2, midRow = yMid * stride;
                    double diffSum = 0.0; int diffN = 0;
                    for (int fx = fillStart + 1; fx <= fillEnd; fx++) { int ic = midRow + fx * 4, ip = midRow + (fx - 1) * 4; diffSum += Math.Abs(buf[ic + 2] - buf[ip + 2]) + Math.Abs(buf[ic + 1] - buf[ip + 1]) + Math.Abs(buf[ic] - buf[ip]); diffN++; }
                    double flatness = diffN > 0 ? diffSum / diffN : 0.0;
                    cand.Flatness = Math.Round(flatness, 1);
                    if (flatness > 26.0 || (barH == 2 && flatness > 2.5)) { cand.RejectReason = "flat"; result.Rejected.Add(cand); continue; }

                    int barEnd = fillEnd, trackLen = 0, tx = fillEnd + 1;
                    while (tx < cw - 4 && (tx - fillStart) < maxTotal) {
                        int ti = midRow + tx * 4;
                        if (!IsNpcTrackColor(buf[ti + 2], buf[ti + 1], buf[ti])) break;
                        barEnd = tx; trackLen++; tx++;
                    }
                    int totalLen = barEnd - fillStart + 1;
                    cand.BarW = totalLen; cand.TrackLen = trackLen;
                    double aspect = totalLen / (double)barH; cand.Aspect = Math.Round(aspect, 2);
                    if (totalLen < minTotal || totalLen > maxTotal || aspect < 3.0 || aspect > 14.5 || ((ct == 2 || ct == 3) && trackLen < 4)) { cand.RejectReason = "geom"; result.Rejected.Add(cand); continue; }
                    int score = (flatness <= 5.0 ? 25 : (flatness <= 10.0 ? 20 : 14)) + 40 + (aspect >= 4.5 && aspect <= 12.0 ? 10 : 5) + (trackLen >= 8 || fillLen >= (int)(38 * scale) ? 10 : 5);
                    if (IsNearBrightTextStroke(buf, stride, cw, ch, fillStart, barEnd, yT, yB)) score -= 22;
                    int aimX = (fillStart + barEnd) / 2, aimY = Math.Max(10, Math.Min(ch - 10, yMid + offsetY));
                    if (lastTargetX >= 0 && lastTargetY >= 0 && (Math.Abs(aimX - lastTargetX) + Math.Abs(aimY - lastTargetY)) <= 90) score += 12;
                    cand.AimX = aimX; cand.AimY = aimY; cand.Score = score; cand.Accepted = (score >= minScore);
                    if (cand.Accepted) result.Accepted.Add(cand); else { cand.RejectReason = "sc=" + score; result.Rejected.Add(cand); }
                }
            }

            result.Accepted.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (result.Accepted.Count > 0) result.Target = result.Accepted[0];
            sw.Stop();
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }

        public static bool CheckDisconnected(WinInfo win) {
            if (!win.Found || win.IsMinimized || Native.IsIconic(win.Hwnd)) return false;
            int w = Math.Max(40, (int)(220 * win.Scale)), h = 6;
            int relX = (win.ClientW - w) / 2, relY = (int)(win.ClientH * 0.44);
            using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb)) {
                if (!CaptureClientRegionShared(win, relX, relY, w, h, bmp)) return false;
                int match = 0, total = 0;
                for (int x = 0; x < w; x += 6) {
                    Color c = bmp.GetPixel(x, h / 2); total++;
                    if (c.R >= 52 && c.R <= 63 && Math.Abs(c.R - c.G) <= 3 && Math.Abs(c.G - c.B) <= 4) match++;
                }
                return (total > 0 && match >= (int)(total * 0.90));
            }
        }

        public static byte[] CapturePng(WinInfo win) {
            if (!win.Found || win.IsMinimized) return null;
            using (Bitmap bmp = new Bitmap(win.ClientW, win.ClientH, PixelFormat.Format32bppArgb)) {
                if (!CaptureClientRegionShared(win, 0, 0, win.ClientW, win.ClientH, bmp)) return null;
                using (MemoryStream ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
            }
        }

        // Exact SPTS Classic v1.36 Dumbbell (Slot 6) 2x5 Weight grid detector (Weight IX -> Weight I).
        // Available weights have opaque cream-gold pill fill AND zero red "Needs ... FS" pixels below the pill.
        public static bool FindMaxAvailableWeightButton(WinInfo win, out int clickClientX, out int clickClientY, out string weightName) {
            clickClientX = -1; clickClientY = -1; weightName = "";
            if (!win.Found || win.IsMinimized || win.ClientW < 300 || win.ClientH < 200) return false;

            using (Bitmap bmp = new Bitmap(win.ClientW, win.ClientH, PixelFormat.Format32bppArgb)) {
                if (!CaptureClientRegionShared(win, 0, 0, win.ClientW, win.ClientH, bmp)) return false;
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, win.ClientW, win.ClientH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try {
                    byte[] buf = new byte[bd.Stride * win.ClientH];
                    Marshal.Copy(bd.Scan0, buf, 0, buf.Length);

                    // 2x5 Weight buttons in order from highest (Weight IX) down to lowest (Weight I); skips Unequip at (0.245, 0.466)
                    string[] names = new string[] { "Weight IX", "Weight VIII", "Weight VII", "Weight VI", "Weight V", "Weight IV", "Weight III", "Weight II", "Weight I" };
                    double[] rxs = new double[] { 0.753, 0.626, 0.499, 0.372, 0.245, 0.753, 0.626, 0.499, 0.372 };
                    double[] rys = new double[] { 0.539, 0.539, 0.539, 0.539, 0.539, 0.466, 0.466, 0.466, 0.466 };

                    int pillDx = Math.Max(14, (int)(win.ClientW * 0.036));
                    int pillDy = Math.Max(4, (int)(win.ClientH * 0.010));
                    int redYOff1 = Math.Max(12, (int)(win.ClientH * 0.022));
                    int redYOff2 = Math.Max(22, (int)(win.ClientH * 0.044));

                    // First verify the Weight menu is actually visible by checking Unequip pill brightness at (0.245, 0.466)
                    int ux = (int)(win.ClientW * 0.245), uy = (int)(win.ClientH * 0.466);
                    int unequipGold = CountCreamGold(buf, bd.Stride, win.ClientW, win.ClientH, ux, uy, pillDx, pillDy);
                    if (unequipGold < 12) return false;

                    for (int i = 0; i < rxs.Length; i++) {
                        int cx = (int)(win.ClientW * rxs[i]);
                        int cy = (int)(win.ClientH * rys[i]);
                        int goldHits = CountCreamGold(buf, bd.Stride, win.ClientW, win.ClientH, cx, cy, pillDx, pillDy);
                        if (goldHits < 14) continue;

                        int redHits = CountNeedsRed(buf, bd.Stride, win.ClientW, win.ClientH, cx, cy + redYOff1, cx, cy + redYOff2, pillDx);
                        if (redHits >= 5) continue; // Locked ("Needs ... FS" label visible underneath!)

                        clickClientX = cx;
                        clickClientY = cy;
                        weightName = names[i];
                        return true;
                    }
                    return false;
                } finally { bmp.UnlockBits(bd); }
            }
        }

        static int CountCreamGold(byte[] buf, int stride, int cw, int ch, int cx, int cy, int dx, int dy) {
            int hits = 0;
            int x0 = Math.Max(0, cx - dx), x1 = Math.Min(cw - 1, cx + dx);
            int y0 = Math.Max(0, cy - dy), y1 = Math.Min(ch - 1, cy + dy);
            for (int y = y0; y <= y1; y += 2) {
                int ro = y * stride;
                for (int x = x0; x <= x1; x += 4) {
                    int idx = ro + x * 4;
                    byte b = buf[idx], g = buf[idx + 1], r = buf[idx + 2];
                    // Opaque available Weight pill is bright warm cream-gold: R>=220, G>=205, B>=140, R>=B+25
                    if (r >= 218 && g >= 204 && b >= 135 && (r - b) >= 22) hits++;
                }
            }
            return hits;
        }

        static int CountNeedsRed(byte[] buf, int stride, int cw, int ch, int cx, int y0, int cx2, int y1, int dx) {
            int hits = 0;
            int x0 = Math.Max(0, cx - dx), x1 = Math.Min(cw - 1, cx + dx);
            y0 = Math.Max(0, y0); y1 = Math.Min(ch - 1, y1);
            for (int y = y0; y <= y1; y += 2) {
                int ro = y * stride;
                for (int x = x0; x <= x1; x += 2) {
                    int idx = ro + x * 4;
                    byte b = buf[idx], g = buf[idx + 1], r = buf[idx + 2];
                    // Red/coral "Needs ... FS" text pixels: R>=185, R-G>=65, R-B>=65
                    if (r >= 185 && (r - g) >= 65 && (r - b) >= 65) hits++;
                }
            }
            return hits;
        }

        public static HealthCheckResult RunHealthCheck() {
            var hc = new HealthCheckResult();
            WinInfo win = Native.GetRobloxWindow();
            hc.RobloxFound = win.Found;
            hc.RobloxMinimized = win.IsMinimized;
            hc.ClientW = win.ClientW;
            hc.ClientH = win.ClientH;
            hc.Scale = win.Scale;
            hc.ScaleOk = (!win.Found || (win.Scale >= 0.95 && win.Scale <= 2.5));
            hc.ControlsReady = true;

            if (win.Found && !win.IsMinimized) {
                HpResult hp = MeasureHpShared(win, true);
                hc.HpBarWorking = hp.CaptureOk && !hp.IsBlackFrame;
                hc.HpDetail = hp.Visible
                    ? string.Format("{0:0.0}% ({1}, c={2})", hp.Pct, hp.Reason, hp.Confidence)
                    : (hp.CaptureOk ? "100% (auto-hidden)" : hp.Reason);
            } else {
                hc.HpBarWorking = false;
                hc.HpDetail = win.IsMinimized ? "Minimized" : "Roblox closed";
            }

            hc.Summary = string.Format("Roblox={0} | HP={1} | Scale={2:0}% | Controls=Ready",
                hc.RobloxFound ? (hc.RobloxMinimized ? "Minimized" : "Found") : "Not found",
                hc.HpBarWorking ? "Working" : hc.HpDetail,
                hc.Scale * 100.0);
            return hc;
        }
    }
}
