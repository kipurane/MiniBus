# Design

## Context

Billing always enables payment sagas. Local SQL has a loopback fallback and Inventory uses direct delivery.

## Goals / Non-Goals

Prevent accidental local state on hosted Billing. Leave processor ordering and CLI maintenance commands unchanged.

## Decisions

Check configuration at the sample registration boundary. A site marker takes precedence over explicit false. Reject malformed explicit flags. Require explicit SQL settings to avoid local fallback. Operators without a site marker opt in explicitly since host concurrency cannot establish deployment topology.

## Risks / Trade-offs

A connection string alone cannot prove shared database identity. Verify deployment settings across replicas. Use measured benchmark results before approving any limits.
