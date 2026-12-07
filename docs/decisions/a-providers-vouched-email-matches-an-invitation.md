---
status: built
release: 0.10.0
from: a consumer
---

# A vouched Google email feeding `IVerifiedAddresses`

Built, as an opt-in per provider and for invitations alone: `o.SignIn.ExternalLogins().EmailVouchedBy("Google", google =>
...)` trusts that scheme to vouch for an email, the app's delegate saying how its answer does (Google: verified, and its
own mailbox or its Workspace domain's). Levee.Identity's `IVerifiedAddresses` then answers it beside the confirmed email
and phone, so an invitation to it is the person's to accept. It's never the account's confirmed address: it finds no
account, signs no one in by a code and links no login, as [a provider's address never
does](an-external-login-linked-to-an-account-that-exists.md). The provider's last answer is kept on its login's row,
attached in the same transaction and removed with it, replaced only by an answer the provider issued later and after the
login was attached, and judged by the app's delegate each time an invitation is matched, so withdrawing or narrowing trust
holds at once and a change at the provider is learned at the login's next sign-in. A scheme names one provider for good.

**Why:** a person invited by their Google address, signing in with Google, shouldn't need a code to an inbox Google has
just vouched for, and every app on an external login would otherwise write that match itself, into account lookup where
it doesn't belong. Matching for an invitation is the one place a provider's word is enough: the invitation already names
the address, and the inviter chose who it's for. Letting the same word find or confirm an account would let the provider
decide who owns one, so that stays a code's alone, and trusting a provider stays the app's explicit choice, never a
default.
