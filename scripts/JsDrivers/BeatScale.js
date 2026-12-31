// 粘贴到「变换 → 缩放」的两个 JS 驱动器，水平缩放改为 "X"。
const axis = "Y";
const amount = { Y: -0.18, X: 0.12 }[axis];

const baseScale = useValue();
const sceneTime = useSceneTime();
const spectrum = useSpectrum();
const muted = useMuted();

const initialPeriod = 60000 / 120;
/** @type {number[]} */
const intervals = [];
let period = initialPeriod;
let lastBeat = -Infinity;
let lastFrame = -Infinity;
let baseline = 0;
let armed = true;
let strength = 0;
let tail = 0;

/** @param {number} now 场景时间（毫秒） */
function bounce(now) {
    const t = (now - lastBeat) / period;
    if (t >= 1) {
        return 0;
    }

    // 前段快速压下，后段拉长回弹。1.44 将衰减后的第一个波峰还原到约 1。
    const phase = easeOut(t);
    const wave = Math.sin(2 * Math.PI * phase) * Math.exp(-1.6 * phase);
    return tail * (1 - phase) ** 3 + strength * 1.44 * wave;
}

/** @param {number} now 鼓点起始时间（毫秒） */
function hit(now) {
    // 提前落拍时从上一拍的当前位置接续，须在更新周期前取样。
    tail = bounce(now);
    const gap = now - lastBeat;
    lastBeat = now;
    strength = 0;

    if (gap > 2100) {
        intervals.length = 0;
        period = initialPeriod;
        return;
    }

    // 取最近四拍间隔的中位数，抵消强弱拍交替时的起音延迟差异。
    intervals.push(gap > 1050 ? gap / 2 : gap);
    if (intervals.length > 4) {
        intervals.shift();
    }
    const sorted = intervals.slice().sort((a, b) => a - b);
    const mid = (sorted.length - 1) / 2;
    const median = (sorted[Math.floor(mid)] + sorted[Math.ceil(mid)]) / 2;
    period = clamp(median, 300, 1000);
}

return () => {
    const now = sceneTime();
    const dt = now - lastFrame;
    lastFrame = now;

    // 前 14 个频段约为 40–148 Hz。用低频均方根跟踪鼓声，避开高频镲片。
    const bands = spectrum();
    let power = 0;
    for (let i = 0; i < 14; i++) {
        power += bands[i] * bands[i];
    }
    const bass = muted() ? 0 : Math.sqrt(power / 14);
    if (dt > 250 || dt < 0) {
        baseline = bass;
        lastBeat = -Infinity;
        armed = true;
        return baseScale();
    }

    if (bass < baseline * 1.05 + 0.003) {
        armed = true;
    } else if (armed && bass > baseline * 1.25 + 0.008) {
        armed = false;
        if (now - lastBeat >= 240) {
            hit(now);
        }
    }
    baseline = lerp(baseline, bass, 1 - Math.exp(-dt / 90));

    // 频谱有起音延迟，在鼓点开始后的短窗口内继续跟踪峰值。
    if (now - lastBeat < 80) {
        strength = Math.max(strength, bass / (bass + 0.18));
    }
    return baseScale() * (1 + amount * bounce(now));
};
