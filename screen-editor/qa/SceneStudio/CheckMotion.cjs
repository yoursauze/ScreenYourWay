// Input: one eight-second, 30 Hz RGBA stream from StudioCheck --frames.
// Count isolated brightness peaks in the night-side city region separately
// from whole-frame differences. A moving highlight can also cause a peak.
'use strict';
const fs = require('node:fs');
const assert = require('node:assert/strict');

function inspect(file, cities) {
    const width = 960, height = 480, bytes = width * height * 4;
    assert.equal(fs.statSync(file).size, 240 * bytes, 'Incomplete RGBA stream');
    const frames = [Buffer.allocUnsafe(bytes), Buffer.allocUnsafe(bytes)];
    const older = new Uint8Array(width * height);
    const previous = new Uint8Array(width * height);
    const differences = [];
    let flashes = 0, peak = 0, total = 0, count = 0;
    const fd = fs.openSync(file, 'r');
    try {
        for (let frame = 0; frame < 240; frame++) {
            const a = frames[frame % 2], b = frames[1 - frame % 2];
            assert.equal(fs.readSync(fd, a, 0, bytes, null), bytes);
            let delta = 0, brightness = 0;
            for (let i = 0; i < bytes; i += 4) {
                brightness += a[i] + a[i+1] + a[i+2];
                if (frame) delta += Math.abs(a[i]-b[i]) + Math.abs(a[i+1]-b[i+1]) + Math.abs(a[i+2]-b[i+2]);
            }
            assert(brightness > 3 * width * height, 'Black frame ' + frame);
            if (frame) {
                assert(delta > 0, 'Identical frames ending at ' + frame);
                differences.push(delta / (3 * width * height));
            }
            if (!cities) continue;
            for (let y = 395; y < 480; y++) {
                for (let x = 650; x < 930; x++) {
                    const p = y * width + x, j = p * 4;
                    const lum = Math.floor((3 * a[j] + 6 * a[j+1] + a[j+2]) / 10);
                    if (frame >= 2) {
                        const jump = previous[p] - Math.max(older[p], lum);
                        if (jump > 20) flashes++;
                        peak = Math.max(peak, jump);
                    }
                    total += lum;
                    count++;
                    older[p] = previous[p];
                    previous[p] = lum;
                }
            }
        }
    } finally {
        fs.closeSync(fd);
    }
    differences.sort((a,b) => a-b);
    const stats = { frames: 240, median: differences[119], p95: differences[227], max: differences[238] };
    if (cities) stats.cities = { flashes, peak, mean: total / count };
    return stats;
}
const stats = inspect(process.argv[2], process.argv[3] === 'Eclipse');
console.log(JSON.stringify(stats));
// Only the stock Eclipse trajectory is calibrated. Leave the raw measurement
// usable for comparing older releases and deliberately edited lighting.
if (stats.cities && process.argv.includes('--verify')) {
    const { flashes, mean } = stats.cities;
    assert(flashes <= 5901 * 0.1, 'Eclipse city flashes regressed: ' + flashes);
    assert(Math.abs(mean - 25.25) <= 25.25 * 0.1, 'Eclipse city brightness changed: ' + mean);
}
