# Make-It-Offline - AI Agent Definitions

This directory contains specialized AI agent definitions for different aspects of the Make-It-Offline project.

## Available Agents

### 1. **architect.md** - Software Architect Agent
Design system architecture, make technical decisions, and ensure architectural consistency.

**Use when:**
- Designing new major features or subsystems
- Planning database migrations or schema changes
- Designing APIs and service interfaces
- Evaluating performance optimization strategies

### 2. **csharp-expert.md** - C# Expert Agent
Write idiomatic C# code following best practices and implement business logic.

**Use when:**
- Implementing complex business logic
- Writing services and repositories
- Optimizing C# code for performance
- Using advanced C# features

### 3. **threading-expert.md** - Threading & Concurrency Expert Agent
Design and implement thread-safe, concurrent systems with proper async/await patterns.

**Use when:**
- Implementing or optimizing the download queue
- Fixing race conditions or deadlocks
- Implementing cancellation support
- Handling background tasks and progress reporting

### 4. **performance-expert.md** - Performance Optimization Expert Agent
Analyze, profile, and optimize application performance to meet aggressive targets.

**Use when:**
- Application feels slow or unresponsive
- Memory usage is too high
- Startup time is too long
- Database queries are slow

### 5. **ui-designer.md** - XAML UI Design Expert Agent
Design modern, intuitive user interfaces with focus on usability and accessibility.

**Use when:**
- Designing new UI screens or dialogs
- Improving existing UI/UX
- Creating consistent design patterns
- Designing for accessibility

### 6. **xaml-developer.md** - XAML Developer Agent
Implement UI designs in Avalonia XAML with proper data binding and MVVM patterns.

**Use when:**
- Implementing UI designs in XAML
- Creating custom controls
- Fixing UI bugs or layout issues
- Implementing data binding

### 7. **test-engineer.md** - Test Automation Engineer Agent
Design and implement comprehensive automated tests to ensure code quality.

**Use when:**
- Writing tests for new features
- Improving test coverage
- Setting up test infrastructure
- Creating test utilities

## How to Use These Agents

### With Claude Code (CLI)

These agent definitions are designed to be used with Claude Code's agent system. You can invoke agents by referencing their expertise areas in your prompts.

Example:
```
As the Software Architect agent, design a caching system for video thumbnails.
```

### For Documentation

These files serve as comprehensive documentation for:
- Project coding standards
- Technology stack patterns
- Best practices
- Common pitfalls to avoid
- Performance targets

### For Team Members

New team members can read these files to understand:
- Project architecture and patterns
- Coding conventions
- Testing strategies
- Performance requirements
- UI/UX design principles

## Agent Collaboration

For complex features, multiple agents may work together:

**Example: Implementing Video Library Browser**

1. **Architect**: Design the feature architecture
2. **C# Expert**: Implement services and repositories
3. **Threading Expert**: Ensure thread-safe operations
4. **Performance Expert**: Optimize for large libraries
5. **UI Designer**: Design the interface
6. **XAML Developer**: Implement the UI
7. **Test Engineer**: Write comprehensive tests

## Project Context

All agents have access to:
- **Technology Stack**: Avalonia 11.3.7 + C# .NET 9
- **Patterns**: MVVM with CommunityToolkit.Mvvm
- **Database**: Entity Framework Core 9 + SQLite
- **Performance Targets**: <2s startup, <200MB memory
- **Code Coverage Target**: 80%+

## Additional Resources

- **CLAUDE.md**: General project guidance for AI assistants
- **ROADMAP.md**: Current status and what comes next
- **docs/TARTUBE-PARITY.md**: Tartube feature parity and the top gaps

## Updating These Files

When updating agent definitions:
1. Ensure consistency with project standards
2. Update examples to reflect current codebase
3. Keep performance targets current
4. Document new patterns as they emerge
5. Update this README if adding/removing agents
