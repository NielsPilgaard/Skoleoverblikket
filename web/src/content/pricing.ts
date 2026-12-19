// Prices in kr. including VAT, per school. Shown by the app's billing page and the marketing site
// (front page, JSON-LD, llms.txt). Must match the Stripe Price IDs in StripeOptions.
export const MONTHLY_PRICE_KR = 300
export const YEARLY_PRICE_KR = 3000
export const YEARLY_EFFECTIVE_MONTHLY_KR = Math.round(YEARLY_PRICE_KR / 12)
export const YEARLY_SAVINGS_KR = MONTHLY_PRICE_KR * 12 - YEARLY_PRICE_KR

export const PARENT_MODULE_MONTHLY_KR = 300
export const PARENT_MODULE_YEARLY_KR = 3000
export const BOARD_MODULE_MONTHLY_KR = 300
export const BOARD_MODULE_YEARLY_KR = 3000

export const ALL_MODULES_YEARLY_TOTAL_KR =
  YEARLY_PRICE_KR + PARENT_MODULE_YEARLY_KR + BOARD_MODULE_YEARLY_KR
