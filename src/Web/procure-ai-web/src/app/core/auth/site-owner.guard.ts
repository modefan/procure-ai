import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthStore } from './auth.store';

/** Pages only the site's owner may open. Sits below `authGuard` (which has loaded the user). The API checks it again. */
export const siteOwnerGuard: CanActivateFn = () => inject(AuthStore).isSiteOwner() || inject(Router).createUrlTree(['/forbidden']);
