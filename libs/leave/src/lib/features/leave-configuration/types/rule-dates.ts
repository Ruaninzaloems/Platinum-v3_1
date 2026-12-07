/** The EMS open-ended sentinel, as an ISO date; ISO dates compare correctly as strings. */
export const OPEN_END = '9999-12-31';

/** True when [aStart, aEnd] and [bStart, bEnd] overlap; a null end is open-ended. Dates are ISO `yyyy-MM-dd`. */
export function rangesOverlap(
  aStart: string,
  aEnd: string | null,
  bStart: string,
  bEnd: string | null,
): boolean {
  return aStart <= (bEnd ?? OPEN_END) && bStart <= (aEnd ?? OPEN_END);
}
