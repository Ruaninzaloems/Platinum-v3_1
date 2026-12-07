import { HttpErrorResponse } from '@angular/common/http';
import { AbstractControl, FormGroup, ValidationErrors, ValidatorFn } from '@angular/forms';

/** Whole numbers only (empty passes; combine with Validators.required). */
export function wholeNumber(control: AbstractControl): ValidationErrors | null {
  const value = control.value as number | null;
  return value === null || value === undefined || Number.isInteger(value)
    ? null
    : { wholeNumber: true };
}

/** Greater than zero (empty passes). */
export function positive(control: AbstractControl): ValidationErrors | null {
  const value = control.value as number | null;
  return value === null || value === undefined || value > 0 ? null : { positive: true };
}

/** At most `places` decimal places (empty passes). */
export function decimalPlaces(places: number): ValidatorFn {
  return (control) => {
    const value = control.value as number | null;
    if (value === null || value === undefined || !Number.isFinite(value)) {
      return null;
    }
    const scaled = Math.round(value * 10 ** places);
    return Math.abs(scaled / 10 ** places - value) < 1e-9 ? null : { decimalPlaces: { places } };
  };
}

/**
 * Puts API validation messages (ProblemDetails `errors` keyed by camelCase field) on matching controls and returns
 * the messages that have no control (record-level errors), for a banner.
 */
export function applyServerErrors(form: FormGroup, error: HttpErrorResponse): string[] {
  const fieldErrors = (error.status === 400 ? error.error?.errors : null) as Record<
    string,
    string[]
  > | null;
  if (!fieldErrors) {
    return [];
  }

  const unplaced: string[] = [];
  for (const [field, messages] of Object.entries(fieldErrors)) {
    const control = field ? form.get(field) : null;
    if (control && control.enabled) {
      control.setErrors({ server: messages[0] });
      control.markAsTouched();
    } else {
      unplaced.push(...messages);
    }
  }
  return unplaced;
}

/** A user-facing message for a failed save that is not a field validation error. */
export function saveFailureMessage(error: HttpErrorResponse, what: string): string {
  const title = (error.error as { title?: string } | null)?.title;
  if (error.status === 409 || error.status === 404) {
    return title ?? `The ${what} was changed by another user. Reload and try again.`;
  }
  if (error.status === 400 && title && !error.error?.errors) {
    return title;
  }
  return `The ${what} could not be saved. Please try again.`;
}

/** Every reason the API gave for refusing an action, as one line (validation messages, else the title). */
export function failureText(error: HttpErrorResponse): string {
  const body = error.error as { title?: string; errors?: Record<string, string[]> } | null;
  const messages = Object.values(body?.errors ?? {}).flat();
  return messages.length ? messages.join(' ') : (body?.title ?? 'please try again.');
}

/** Standard message for a control's current error, given its label. */
export function controlError(control: AbstractControl, label: string): string | null {
  if (!control.invalid || !control.touched) {
    return null;
  }
  const errors = control.errors ?? {};
  if (errors['server']) {
    return errors['server'] as string;
  }
  if (errors['matDatepickerParse']) {
    return 'Enter a valid date (dd/mm/yyyy).';
  }
  if (errors['required']) {
    return `${label} is required.`;
  }
  if (errors['maxlength']) {
    return `${label} cannot be longer than ${errors['maxlength'].requiredLength} characters.`;
  }
  if (errors['wholeNumber']) {
    return `${label} must be a whole number.`;
  }
  if (errors['decimalPlaces']) {
    return `${label} can have at most ${errors['decimalPlaces'].places} decimal places.`;
  }
  if (errors['positive']) {
    return `${label} must be greater than 0.`;
  }
  if (errors['min']) {
    return errors['min'].min === 0
      ? `${label} cannot be negative.`
      : `${label} must be at least ${errors['min'].min}.`;
  }
  if (errors['max']) {
    return `${label} cannot exceed ${errors['max'].max}.`;
  }
  if (errors['message']) {
    return errors['message'] as string;
  }
  return `${label} is invalid.`;
}

/** Saves a downloaded file, using the server's Content-Disposition file name when present. */
export function saveDownload(
  blob: Blob,
  contentDisposition: string | null,
  fallbackName: string,
): void {
  const name = fileNameFrom(contentDisposition) ?? fallbackName;
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  document.body.appendChild(link);
  link.click();
  link.remove();
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

export function fileNameFrom(contentDisposition: string | null): string | null {
  if (!contentDisposition) {
    return null;
  }
  const encoded = /filename\*=UTF-8''([^;]+)/i.exec(contentDisposition);
  if (encoded) {
    return decodeURIComponent(encoded[1]);
  }
  const plain = /filename="?([^";]+)"?/i.exec(contentDisposition);
  return plain ? plain[1] : null;
}
