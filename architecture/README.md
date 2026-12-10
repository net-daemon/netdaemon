# Architecture Decision Records (ADRs)

This directory contains Architecture Decision Records (ADRs) documenting significant architectural, API, and design decisions for NetDaemon.

## What is an ADR?

An ADR is a short, version-controlled markdown document that captures a single architectural decision along with its context, proposed user-facing API, technical design, alternatives considered, and consequences.

## Workflow

1. Copy [adr-template.md](adr-template.md) to `NNNN-short-kebab-title.md` using the next sequential 4-digit number.
2. Start with status **`Proposed`** and open a Pull Request for review and discussion.
3. Once maintainers reach consensus, update the status to **`Accepted`** (or **`Rejected`**) and merge.
4. ADRs are immutable once accepted. If a decision changes later, create a new ADR that sets `Supersedes: NNNN` and update the older ADR's status to **`Superseded by NNNN`**.

## Statuses

| Status | Meaning |
| --- | --- |
| `Proposed` | Under discussion and design review |
| `Accepted` | Approved for implementation |
| `Implemented` | Accepted and shipped in NetDaemon |
| `Rejected` | Considered and intentionally not adopted |
| `Deprecated` | No longer recommended, without a direct replacement |
| `Superseded by NNNN` | Replaced by a newer ADR |

## Index

| ADR | Title | Status | Date |
| --- | --- | --- | --- |
| [0001](0001-actionable-notifications.md) | Strongly-Typed Actionable Notifications | Implemented | 2026-12-09 |
