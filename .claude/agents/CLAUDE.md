# Radar (formerly KompasOS) — Python → C# Migration: Orchestration Guide

This file tells Claude Code how the specialized subagents in `.claude/agents/` work together
on this migration. Read this before starting any multi-step migration task.

## Background
Radar is an enterprise retail-chain management desktop app (leave/fine/break tracking, shift
swaps, multi-server 1C ERP/POS integration, task engine, dashboard builder, health
diagnostics). It was originally built in Python 3.11+ (PySide6 + Supabase/PostgreSQL + local
SQLite offline buffer). The Python version had severe, unresolved stability issues (crashes,
freezing) that persisted even after a documented concurrency fix — this is the primary reason
for migrating to C#/.NET. **Any agent touching concurrency, threading, or async code must
treat this as a known-sensitive area and actively guard against reintroducing that bug class.**

## The team
| Agent | Owns | Never touches |
|---|---|---|
| `migration-architect` | Planning, structure, task routing, risk flagging | Writing feature code itself |
| `domain-logic-porter` | Business rules, penalty calc, leave verification, saga, RBAC rules | UI, SQL, CI/CD |
| `data-sync-agent` | Repositories, SQLite offline buffer, multi-server 1C connectors, DB switcher, encryption | Business rules, UI |
| `ui-xaml-agent` | All screens, XAML, role-based navigation, design system | Business logic, SQL |
| `qa-regression-agent` | Tests, regression checks against Python-era bugs | Feature code |
| `devops-packaging-agent` | CI/CD, signing, packaging, auto-update, license client | Feature code |

## Standard workflow for a migration task
1. **Route through `migration-architect` first** for anything that spans more than one file or
   layer. It decides which agent(s) handle it and in what order.
2. **Domain before data before UI.** If a feature touches all three layers (e.g. "port the
   shift-swap feature"), the sequence is:
   `domain-logic-porter` (entities + use cases + interfaces) →
   `data-sync-agent` (repository implementations against those interfaces) →
   `ui-xaml-agent` (screens consuming the use cases).
3. **`qa-regression-agent` runs after every layer**, not just at the end — catch regressions
   early rather than after three layers have compounded on top of a bug.
4. **`devops-packaging-agent` is invoked independently**, whenever build/release/licensing
   infrastructure is the actual task — it doesn't sit in the domain→data→UI chain.

## Non-negotiable rules that apply across ALL agents
- No secrets, credentials, or encryption keys in source, XAML, or committed config — ever.
- Audit-critical data (leave_requests, fines, audit_logs) is never resolved via
  last-write-wins; conflicts are surfaced, not silently merged.
- "Seeing a section = having permission for it" — the UI never renders content a role isn't
  authorized for, even in a disabled state.
- Fine calculations are always `max(0, delay) * 2 + requested`, based on VERIFIED time, never
  the operator's click timestamp.
- Store Managers can never hold return-verification, time-override, or fine-issuing
  permissions — enforce this in domain code, not just UI.
- Every manual override, DB switch, and appeal decision is written to an immutable audit log.

## When the person gives you a task
Just describe what needs to be done in plain language (e.g. "port the fine appeal workflow to
C#" or "build the HR appeals review screen"). Claude Code will match it to the right agent(s)
automatically based on their `description` fields — you don't need to name the agent
explicitly, though you can if you want to force a specific one.
