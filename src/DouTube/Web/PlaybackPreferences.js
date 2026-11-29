((root) => {
    const knownHeights = { highres: 4320, large: 480, medium: 360, small: 240, tiny: 144 };
    function height(quality) {
        if (Object.hasOwn(knownHeights, quality)) return knownHeights[quality];
        const match = /^hd(\d+)$/.exec(quality);
        return match ? Number(match[1]) : 0;
    }

    function chooseQuality(levels, preference) {
        if (preference === 'auto') return 'auto';
        const available = [...new Set(Array.isArray(levels) ? levels : [])]
            .filter(level => typeof level === 'string' && height(level) > 0)
            .sort((left, right) => height(right) - height(left));
        if (!available.length) return null;
        const maximum = preference === 'highest' ? Infinity : height(preference);
        return available.find(level => height(level) <= maximum) || available.at(-1);
    }

    // Keep selection separate from the live player so resolution ordering and
    // unavailable-resolution fallback can be checked without a network session.
    const helpers = Object.freeze({ height, chooseQuality });
    if (typeof module === 'object' && module.exports) module.exports = helpers;
    else root.__ytDesktopQuality = helpers;
})(globalThis);
