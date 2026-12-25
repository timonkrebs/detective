import { Provider } from '@angular/core';
import {
  MAT_TOOLTIP_DEFAULT_OPTIONS,
  MatTooltipDefaultOptions,
} from '@angular/material/tooltip';

// The help text of a column opens over the slider. The mouse must get through
// it, because the text would stay open for as long as the mouse is on it.
const options: MatTooltipDefaultOptions = {
  showDelay: 0,
  hideDelay: 0,
  touchendHideDelay: 1500,
  disableTooltipInteractivity: true,
};

export const clickThroughTooltips: Provider = {
  provide: MAT_TOOLTIP_DEFAULT_OPTIONS,
  useValue: options,
};
