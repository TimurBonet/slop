const GIB = 1024 ** 3;
const MIB = 1024 ** 2;

export function bytes(value) {
  if (value >= GIB) {
    return `${(value / GIB).toFixed(1).replace('.', ',')} ГБ`;
  }
  return value >= MIB ? `${Math.round(value / MIB)} МБ` : `${Math.max(1, Math.round(value / 1024))} КБ`;
}

export function context(tokens) {
  if (tokens % 1024 !== 0) {
    return tokens.toLocaleString('ru-RU');
  }
  return tokens >= 1048576 ? `${tokens / 1048576}M` : `${tokens / 1024}K`;
}

export function tokens(value) {
  if (value < 1000) {
    return String(value);
  }
  return `${(value / 1000).toFixed(value < 10000 ? 1 : 0).replace('.', ',')} тыс.`;
}

export function plural(count, one, few, many) {
  const tens = count % 100;
  const units = count % 10;
  if (tens >= 11 && tens <= 14) {
    return `${count} ${many}`;
  }
  if (units === 1) {
    return `${count} ${one}`;
  }
  return units >= 2 && units <= 4 ? `${count} ${few}` : `${count} ${many}`;
}

export function duration(seconds) {
  if (seconds < 60) {
    return `${Math.max(1, Math.round(seconds))} с`;
  }
  const minutes = Math.round(seconds / 60);
  return minutes < 60 ? `${minutes} мин` : `${Math.floor(minutes / 60)} ч ${minutes % 60} мин`;
}

export function time(value) {
  return new Date(value).toLocaleTimeString('ru-RU');
}

// A model that cannot see gets the text recognized in the pictures instead of them.
export function fileTokens(file, canSee) {
  return file.textTokens + (canSee ? file.pictureTokens : file.pictureTextTokens);
}

// Same rule as TokenEstimator in the program.
export function estimateTokens(text) {
  let latin = 0;
  let cyrillic = 0;
  let other = 0;
  for (const symbol of text) {
    const code = symbol.codePointAt(0);
    if (code < 128) {
      latin++;
    } else if (code >= 0x400 && code <= 0x4ff) {
      cyrillic++;
    } else {
      other++;
    }
  }
  return Math.ceil(latin / 3.4 + cyrillic / 2.6 + other / 1.2);
}
