# Design

## Context

The Windows PR job runs quick checks. Interactive Aspire and isolated integration use different readiness checks.

## Goals / Non-Goals

Cover a fresh Windows checkout in PowerShell. Keep CI, emulator topology and shared services unchanged.

## Decisions

Keep installation and offline checks independent of container prerequisites. Point sample and site readers to one README procedure. Check Linux engine mode, service readiness, schema completion and shutdown explicitly.

## Risks / Trade-offs

Tool versions and PATH can drift. Include version probes and require separate Windows evidence because local parsing cannot confirm Windows installation or service startup.
