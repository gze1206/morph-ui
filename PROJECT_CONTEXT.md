# MorphUI — Product Vision & Architecture Context

## 0. Document Purpose

이 문서는 MorphUI의 제품 비전, 문제 정의, 설계 철학,
기술적 목표, 아키텍처, 최적화 전략, AI Integration,
개발 방향 및 장기적인 로드맵을 정의한다.

AI Agent가 프로젝트의 전체 맥락을 이해하고,
아키텍처 설계, 코드 구현, 기술적 의사결정 및 리뷰에
일관되게 참여할 수 있도록 작성되었다.

MorphUI는 일회성 PoC가 아닌 장기적으로 발전시킬
독립적인 소프트웨어 프로덕트이다.

이 문서에 기술된 모든 기능이 이미 구현되었다고 가정하지 않는다.
아키텍처 및 구현 전략에는 아직 검증되지 않은 가설과 제안이 포함된다.

현재 저장소는 해커톤에서 시작한 실험 단계다. 이 문서는 장기 목표를 적은
비전 문서이고, 구현된 범위와 검증 근거는 [README](README.md)와
[UIL v1 문서](docs/uil-v1.md)를 따른다.


# 1. Product Identity

- Project Name: MorphUI
- Category: AI-Native Engine-Agnostic Optimizing UI Compiler
- Primary Domain: Game UI
- Primary Language: F#
- Secondary Languages: C#, TypeScript, GDScript
- Paradigms:
  - Functional Programming
  - Declarative UI
  - Compiler-Oriented Architecture
  - Reactive Programming
  - Incremental Computation
  - Data-Oriented Design

## 1.1 Tagline

One intent. Many engines.

## 1.2 Alternative Taglines

- Compose deeply. Execute flat. Render anywhere.
- AI generates intent. The compiler optimizes execution.
- Write once. Optimize automatically. Render anywhere.
- Declarative by design. Optimized by compilation.
- One definition. Multiple targets.

## 1.3 Product Definition

MorphUI는 F#의 함수형 프로그래밍 기능을 적극적으로 활용하여
게임 UI를 선언적으로 구성하고, 이를 엔진 중립적인 중간 표현
(Intermediate Representation, IR)으로 컴파일한 뒤,
각 게임 엔진 및 렌더링 환경에 적합한 형태로 최적화하고
배포할 수 있는 UI 컴파일러 및 런타임 시스템이다.

Flutter와 유사한 선언형 UI 저작 경험을 제공하되,
특정 렌더링 엔진 또는 런타임에 종속되지 않는 것을 목표로 한다.

MorphUI는 단순한 Cross-Platform UI Framework가 아니라
다음 요소를 결합한 개발 인프라이다.

- Functional UI Authoring Framework
- Semantic UI Intermediate Representation
- Optimizing UI Compiler
- Multi-target Backend Architecture
- Reactive UI Runtime
- AI-oriented UI Authoring Interface
- Structured UI Mutation Protocol
- UI Validation and Inspection Infrastructure
- UI Profiling and Optimization Infrastructure

개념적으로 게임 UI 분야의 LLVM과 유사한 방향을 지향한다.

단, LLVM과 같은 범용 프로그래밍 언어 컴파일러가 아니라
UI 도메인에 특화된 컴파일러 시스템이라는 점에서 차이가 있다.


# 2. Product Vision

MorphUI의 궁극적인 목표는 UI의 논리적 의도와
물리적인 실행 방식을 분리하는 것이다.

인간과 AI는 UI가 무엇이어야 하는지를 선언하고,
컴파일러는 UI를 어떻게 실행할 것인지를 결정한다.

개발자는 다음 사항에 집중할 수 있어야 한다.

- UI의 의미
- 컴포넌트 구성
- 레이아웃
- 디자인
- 데이터 바인딩
- 상태 및 상호작용
- 사용자 경험
- 게임 도메인 로직

컴파일러와 Backend는 다음 사항을 담당한다.

- 엔진별 UI 객체 생성
- 레이아웃 계산 및 최적화
- 계층 구조 최적화
- 증분 업데이트
- 렌더링 최적화
- 리소스 관리
- 직렬화
- 엔진별 Native Asset 생성
- 런타임 실행 전략

동일한 UI 정의를 여러 게임 엔진에서 활용할 수 있어야 하며,
AI가 엔진별 저수준 API를 직접 이해하지 않아도
UI를 생성, 조회, 수정, 검증 및 최적화할 수 있어야 한다.


# 3. Problem Statement

## 3.1 Engine Fragmentation

게임 엔진마다 UI를 구성하고 제어하는 방식이 다르다.

Unity uGUI:
- GameObject
- RectTransform
- Canvas
- CanvasRenderer
- LayoutGroup
- ContentSizeFitter
- Image
- TextMeshPro
- EventSystem

Unity UI Toolkit:
- VisualElement
- UXML
- USS
- Flexbox-like Layout
- Event System
- Data Binding

Godot:
- Control
- Container
- Theme
- Signal
- Scene Tree
- CanvasItem

Phaser:
- GameObject
- Container
- Display List
- Input System

Three.js:
- Object3D
- Mesh
- Geometry
- Material
- Texture
- Raycasting
- InstancedMesh

Web:
- HTML DOM
- CSS
- JavaScript
- Browser Event System

동일한 UI 의도를 구현하더라도 엔진마다 상당량의
코드와 에셋을 다시 작성해야 한다.

기존 게임 UI 시스템은 UI의 의미와 표현 방식이
특정 엔진의 구현 세부 사항과 강하게 결합되어 있다.


## 3.2 AI 기반 게임 UI 개발의 한계

현재 AI 기반 코딩 시스템은 HTML, CSS 및 일반적인
웹 프레임워크를 이용한 UI 개발에는 비교적 능숙하다.

그러나 게임 UI 개발에서는 다음과 같은 어려움이 존재한다.

- 엔진별 API 차이
- 에디터와 런타임의 차이
- Scene 및 Prefab의 복잡한 직렬화 구조
- 코드와 에셋의 결합
- 복잡한 GameObject 및 Node 계층 구조
- 게임 상태와 UI 상태의 결합
- 데이터 바인딩
- 게임패드 포커스 탐색
- 동적 해상도 및 종횡비
- World-space UI
- 애니메이션
- 렌더링 및 성능 최적화
- 엔진별 Best Practice

AI가 특정 게임 엔진의 저수준 API를 직접 사용하여 UI를 생성하면
시각적으로 정상적이더라도 내부 구현이 비효율적일 수 있다.

대표적인 사례:

- 과도한 LayoutGroup 중첩
- 불필요한 GameObject 또는 Node 생성
- UI Tree 전체 재생성
- 불필요한 레이아웃 재계산
- 비효율적인 Canvas 분할
- 과도한 Observable Subscription
- 불필요한 GC Allocation
- 비효율적인 Draw Call
- Virtualization이 없는 대규모 Collection UI

MorphUI는 AI 자체의 지능을 향상시키는 대신,
AI가 UI를 이해하고 조작할 수 있는 환경을 개선한다.

이는 AI의 Observation Space와 Action Space를
UI 도메인에 맞게 재설계하는 접근이다.


## 3.3 Hierarchical UI Performance

Unity uGUI 등 기존 게임 UI 시스템은 계층 구조를 기반으로 한다.

Flutter Widget Tree나 HTML DOM과 유사한 깊은 논리적 UI 구조를
GameObject 또는 Node 계층으로 그대로 표현하면
상황에 따라 성능 문제가 발생할 수 있다.

대표적인 비용:

- Transform Hierarchy Traversal
- Component Lookup
- Layout Dirty Propagation
- LayoutRebuilder
- Nested LayoutGroup
- ContentSizeFitter
- Measure / Arrange Pass
- Canvas Rebuild
- Canvas Rebatching
- Excessive GameObject Count
- GC Allocation
- Event Dispatch
- Raycast

문제의 본질은 계층 구조 자체가 아니다.

UI의 논리적 구조와 물리적인 실행 구조가
강하게 결합되어 있다는 점이 핵심 문제이다.

MorphUI는 깊은 논리적 계층 구조를 허용하되,
실제 실행 구조는 컴파일러가 최적화하도록 한다.


# 4. Core Design Philosophy

## 4.1 Separate Intent from Execution

UI의 의도와 실행 구현을 분리한다.

Authoring Layer:
- What the UI should be.

Compiler Layer:
- How the UI can be optimized.

Backend Layer:
- How the UI is executed on a particular target.


## 4.2 Logical Tree != Physical Tree

개발자 및 AI가 사용하는 Logical UI Tree와
실제 엔진에서 생성되는 Physical UI Tree는
동일할 필요가 없다.

예시 Logical Tree:

Inventory
  Panel
    Padding
      Column
        Grid
          ItemSlot
            Stack
              Image
              Text
              Border

예시 Physical Tree:

Canvas
  Background
  ItemImage
  ItemQuantityText
  ItemBorder

Padding, Column, Grid 등의 논리적 Layout Node가
반드시 물리적인 GameObject 또는 Control로 존재할 필요는 없다.

컴파일러가 해당 노드의 레이아웃 의미를 분석하고,
최종적인 위치 및 크기를 계산한 후,
실제로 필요한 객체만 생성할 수 있다.

단, Flattening은 원래 UI의 의미를 보존해야 한다.

- Transform
- Clipping
- Masking
- Visibility
- Opacity
- Z-order
- Event Propagation
- Focus Navigation
- Accessibility
- Hit Testing

제거된 논리적 노드의 역할은 필요할 경우
별도의 실행 데이터 및 알고리즘으로 보존한다.


## 4.3 The IR Is the Contract

F# DSL은 MorphUI의 중요한 Authoring Interface이지만,
시스템의 유일한 표현 방식은 아니다.

MorphUI의 핵심 규약은 Semantic UI IR이다.

다양한 Frontend가 동일한 IR을 생성할 수 있어야 한다.

- F# DSL
- C# DSL
- TypeScript DSL
- JSON
- AI Agent
- Visual Editor
- Design Tool Importer
- External Generator

다양한 Backend가 동일한 IR을 소비할 수 있어야 한다.

- Unity uGUI
- Unity UI Toolkit
- Godot
- Phaser
- Three.js
- HTML / CSS
- Custom Renderer

IR Schema와 Serialization Format은 분리한다.


## 4.4 Optimize by Compilation

UI 최적화를 개발자의 숙련도에만 의존하지 않는다.

가능한 최적화는 Compiler Pass로 구현하고,
UI를 컴파일하는 과정에서 자동으로 적용한다.

개발자가 작성한 선언형 UI가 복잡하더라도
실행 구조는 최대한 효율적으로 구성한다.


## 4.5 AI-Native, Not AI-Dependent

MorphUI는 AI가 사용하기 좋은 시스템이어야 하지만,
AI가 없으면 사용할 수 없는 시스템이어서는 안 된다.

다음 작업은 결정적이고 재현 가능해야 한다.

- Compilation
- Validation
- Optimization
- Serialization
- Runtime Execution
- Patch Application
- Export

AI는 이러한 시스템 위에서 동작하는 Authoring Agent이자
Optimization Agent가 될 수 있다.

핵심 런타임 및 컴파일러는 LLM 호출에 의존하지 않는다.


## 4.6 Engine Independence Without Lowest Common Denominator

모든 엔진이 동일한 기능을 제공하지 않는다.

엔진 독립성을 확보하기 위해 모든 기능을
최소 공통 기능으로 제한하는 것은 지양한다.

대신 다음 구조를 사용한다.

- Core Specification
- Backend Capabilities
- Target-specific Extensions
- Explicit Fallback Policies
- Compilation Diagnostics

엔진 고유 기능을 지원하되,
이식성이 깨지는 지점을 명시적으로 표현할 수 있어야 한다.


# 5. High-Level Architecture

Human Developer / AI Agent / Visual Editor
                    |
                    v
           Authoring Frontends
       F# DSL / JSON / Other DSLs
                    |
                    v
             Semantic UI HIR
                    |
                    v
          Validation / Normalization
                    |
                    v
              Core UI MIR
                    |
                    v
             Optimization Passes
                    |
                    v
            Target-specific LIR
                    |
         +----------+----------+
         |          |          |
         v          v          v
      Unity       Godot       Web
      Backend     Backend     Backend
         |          |          |
         v          v          v
      Runtime     Runtime     Runtime
      / Assets    / Assets    / Assets

외부 도구 및 AI Agent는 IR을 조회하고 수정할 수 있다.

Compiler 및 Runtime은 다음 정보를 외부에 제공한다.

- Diagnostics
- Layout Inspection
- Profiling Data
- Optimization Reports
- Source Mapping
- Runtime Snapshots
- Rendered Screenshots


# 6. Functional Authoring Layer

## 6.1 Why F#

F#은 MorphUI의 Authoring Layer와 Compiler 구현에
적합한 언어로 판단한다.

활용할 언어 기능:

- Discriminated Unions
- Immutable Records
- Computation Expressions
- Pattern Matching
- Higher-order Functions
- Function Composition
- Type Inference
- Generic Programming
- Units of Measure
- Result Types
- .NET Interoperability

F#의 함수형 프로그래밍 기능을 통해
복잡한 UI를 작은 컴포넌트로 분해하고,
이를 선언적으로 합성할 수 있어야 한다.


## 6.2 Declarative DSL

Flutter와 유사한 선언형 UI 저작 경험을 목표로 한다.

다음은 개념적인 DSL 예시이며,
실제 Computation Expression 문법은 아직 확정되지 않았다.

    ui {
        panel "inventory" {
            width 480
            padding 16
            background Theme.Panel

            column {
                spacing 12

                text "Inventory" {
                    fontSize 24
                }

                grid {
                    columns 6
                    spacing 8

                    for item in bind Inventory.Items do
                        itemSlot item
                }
            }
        }
    }

DSL은 다음 특성을 갖는 것을 목표로 한다.

- Composability
- Type Safety
- Reusability
- Semantic Explicitness
- Deterministic Compilation
- Static Analyzability
- Minimal Boilerplate

임의의 F# 함수 및 Closure를 그대로 IR에 저장하거나
다른 런타임으로 직렬화할 수 있다고 가정하지 않는다.

엔진 간 전달이 필요한 동작은
분석 가능한 Expression AST 또는 Action Reference로 변환한다.


## 6.3 Functional Abstractions

모든 기능을 Monad로 구현해야 하는 것은 아니다.

각각의 문제에 적절한 함수형 추상화를 선택한다.

Reader:
- Theme Context
- Locale Context
- Platform Context
- Compilation Environment

State:
- ID Allocation
- Compiler State
- Builder State

Writer:
- Diagnostics
- Asset Dependencies
- Compilation Metadata

Result:
- Validation Failure
- Compilation Failure
- Error Propagation

Validation Applicative:
- 독립적인 Validation Error의 동시 수집
- 의존성이 없는 검사 작업의 합성

Free Monad / Effect AST:
- 분석 및 직렬화 가능한 UI Action
- 실행과 선언의 분리

Applicative:
- 독립적인 UI 구성 요소의 합성

Combinators:
- Layout Composition
- Component Composition
- Style Composition

Observable / FRP:
- Reactive Data Binding
- UI State Propagation

Monad Transformer 또는 Effect System의 도입 여부는
실제 복잡도 및 필요성에 따라 판단한다.

함수형 추상화 자체가 제품의 목적이 되어서는 안 된다.


## 6.4 Component Model

재사용 가능한 Semantic Component를 지원한다.

대표적인 게임 UI Component:

- HealthBar
- ManaBar
- SkillSlot
- InventorySlot
- EquipmentSlot
- CharacterPortrait
- QuestTracker
- DamageIndicator
- Minimap
- Tooltip
- Dialog
- SkillTreeNode
- ShopItem
- ItemComparisonPanel

Component는 다음 요소를 포함할 수 있다.

- Typed Properties
- Child Components
- State Bindings
- Style Tokens
- Semantic Roles
- Event Contracts
- Layout Constraints
- Backend-specific Extensions

AI가 InventorySlot의 내부 구현을 모두 이해하지 않아도
해당 컴포넌트의 의미 및 사용 방법을 이해할 수 있어야 한다.


# 7. Intermediate Representation

## 7.1 HIR — High-Level Intermediate Representation

HIR은 인간 및 AI의 UI 의도를 표현하는 계층이다.

포함 가능한 정보:

- Semantic Components
- Layout Intent
- Component Properties
- Design Tokens
- Semantic Roles
- Accessibility Metadata
- Localization References
- Data Bindings
- Event References
- Conditional UI
- Repeated UI
- Responsive Rules
- Animation Intent
- Stable Node IDs

예를 들어 InventorySlot은 HIR에서
하나의 의미론적 컴포넌트로 존재할 수 있다.


## 7.2 MIR — Mid-Level Intermediate Representation

MIR은 엔진 중립적인 구체적 실행 의미를 표현한다.

포함 가능한 정보:

- Normalized UI Tree
- Layout Constraints
- Style Table
- Resource References
- State Graph
- Binding Expression Graph
- Event Graph
- Focus Graph
- Animation Timeline
- Dependency Graph
- Conditional Structures
- Repeated Templates
- Clipping Semantics
- Rendering Order

HIR의 고수준 Semantic Component는
MIR에서 보다 구체적인 UI Primitive로 분해된다.


## 7.3 LIR — Low-Level Intermediate Representation

LIR은 특정 Backend에서 실행하기 적합한 표현이다.

포함 가능한 정보:

- Flat Node Arrays
- Layout Buffers
- Compiled Layout Program
- Binding Program
- Dirty Flag Table
- Dependency Table
- Draw Command List
- Instance Buffers
- Asset Tables
- Event Dispatch Tables
- Target-specific Metadata

예시:

Unity:
- RectTransform Specification
- Canvas Partition
- Native Component Mapping

Godot:
- Control Specification
- CanvasItem Draw Commands
- Native Node Mapping

Three.js:
- Mesh Specification
- Instance Buffer
- Material and Texture Tables

Web:
- DOM Specification
- HTML / CSS / JS
- Browser Event Mapping

HIR, MIR, LIR의 정확한 경계와 데이터 구조는
구현 및 검증 과정에서 조정할 수 있다.

초기 구현에서 세 계층을 모두 복잡하게 분리할 필요는 없다.


## 7.4 Semantic Metadata

IR은 단순한 Visual Tree가 아니라
Semantic UI Representation을 지향한다.

예시:

    {
      "id": "player.health",
      "type": "ProgressBar",
      "semanticRole": "HealthIndicator",
      "value": {
        "binding": "Player.Health"
      },
      "maxValue": {
        "binding": "Player.MaxHealth"
      },
      "importance": "Critical",
      "visibility": "InCombat"
    }

AI는 단순히 사각형과 색상을 수정하는 것이 아니라
게임 UI의 의미를 이해하고 조작할 수 있어야 한다.

Semantic Role 예시:

- HealthIndicator
- ResourceIndicator
- InventoryItem
- SkillAction
- Navigation
- CombatAlert
- QuestObjective
- EquipmentSlot
- SelectionIndicator
- CriticalInformation


## 7.5 Stable Identity

UI Node와 Component Instance에는
가능한 한 안정적인 식별자를 제공한다.

Stable ID는 다음 기능의 기반이 된다.

- Structured Mutation
- Incremental Compilation
- Runtime Reconciliation
- Hot Reload
- Source Mapping
- Selection
- State Preservation
- Animation Targeting
- Undo / Redo
- AI Query

반복 컴포넌트는 배열 인덱스가 아니라
도메인 데이터의 Stable Key를 사용할 수 있어야 한다.


# 8. UI Model

## 8.1 Core Primitives

초기 지원 후보:

- Container
- Panel
- Text
- Image
- Button
- ProgressBar
- Spacer
- ScrollView
- List
- Grid
- Stack
- Conditional
- Repeat
- CustomComponent

추가 지원 후보:

- Slider
- InputField
- Toggle
- Dropdown
- TabView
- Tooltip
- Modal
- Canvas
- VectorShape
- WorldSpacePanel
- RenderTexture
- Mask
- Portal


## 8.2 Layout Model

지원할 Layout 개념:

- Absolute Positioning
- Anchor-based Positioning
- Row
- Column
- Stack
- Grid
- Flex-like Layout
- Padding
- Margin
- Spacing
- Alignment
- Intrinsic Size
- Min / Max Size
- Aspect Ratio
- Responsive Constraints

Length 표현의 예시:

    type Length =
        | Auto
        | Pixels of float32
        | Percent of float32
        | Fill of weight: float32

모든 Layout 기능을 초기부터 구현하기보다는
정적이고 분석 가능한 Layout부터 지원한다.

최종적으로 동적 해상도, 종횡비, 폰트 크기,
Localization 및 데이터 변경을 처리해야 한다.


## 8.3 Style Model

Style은 Backend-specific Property와 분리된
엔진 중립적인 표현을 우선한다.

- Colors
- Typography
- Font References
- Background
- Border
- Corner Radius
- Opacity
- Spacing
- Alignment
- Shadow
- Gradient
- Texture
- Sprite
- Interaction State Styles

Design Token을 지원한다.

예시:

- Theme.Color.Primary
- Theme.Color.Panel
- Theme.Color.Legendary
- Theme.Spacing.Small
- Theme.Font.Title
- Theme.Font.Body

Style 중복 제거와 Theme 단위 갱신이 가능해야 한다.


## 8.4 State and Binding

Game State와 UI State를 구분한다.

Game State:
- Player.Health
- Player.Mana
- Inventory.Items
- Quest.Progress
- Character.Equipment

UI State:
- SelectedItem
- SelectedTab
- ScrollOffset
- HoveredElement
- FocusedElement
- ModalVisibility

Binding은 가능한 한 분석 가능한 AST로 표현한다.

예시:

    type BindingExpr =
        | Constant of Value
        | StateRef of StateId
        | Add of BindingExpr * BindingExpr
        | Multiply of BindingExpr * BindingExpr
        | Clamp of BindingExpr * float32 * float32
        | Conditional of BindingExpr * BindingExpr * BindingExpr

임의의 함수가 필요한 경우 Host Function 또는
Backend Extension으로 등록하는 방식을 고려한다.

단, 해당 표현식의 분석 가능성 및 이식성 제한을
명시적으로 표현해야 한다.


## 8.5 Events and Actions

IR에는 엔진 고유 Event Handler나
직렬화할 수 없는 Closure를 저장하지 않는다.

대신 Action Reference 또는 Effect AST를 사용한다.

예시:

    {
      "event": "OnClick",
      "action": {
        "type": "Dispatch",
        "message": "Inventory.Equip",
        "arguments": {
          "itemId": "$item.id"
        }
      }
    }

지원할 수 있는 Action:

- Dispatch Message
- Invoke Registered Action
- Set UI State
- Navigate
- Open Modal
- Close Modal
- Start Animation
- Emit Event

게임 도메인 로직 자체는 Host Application에 존재할 수 있다.


# 9. Compilation Architecture

## 9.1 Compiler Pipeline

1. Authoring Evaluation
2. AST / HIR Generation
3. Schema Validation
4. Semantic Validation
5. Component Expansion
6. Style Resolution
7. Binding Analysis
8. Layout Normalization
9. Dependency Analysis
10. Optimization
11. Target Capability Validation
12. Target Lowering
13. Artifact Generation
14. Diagnostic and Report Generation

Compiler Pass는 가능한 한 독립적으로 구성한다.

F#의 Immutable Data Structure 및 Pattern Matching을 활용한다.

각 Pass는 입력과 출력이 명확해야 하며
테스트 및 재현이 가능해야 한다.


## 9.2 Optimization Passes

일반적인 컴파일러 최적화 기법을 UI 도메인에 적용한다.

### Constant Folding

고정 크기, 위치, 여백, 표현식 등을
컴파일 타임에 계산한다.

### Partial Evaluation

정적으로 결정 가능한 UI 레이아웃 및 스타일을
미리 계산한다.

동적 상태에 의존하는 부분만 런타임에 남긴다.

### Dead Node Elimination

실행 결과에 기여하지 않는 UI Node를 제거한다.

단, Semantic Role, Event, Focus 등의 역할이 있는 Node를
시각적으로 보이지 않는다는 이유만으로 제거하지 않는다.

### Tree Flattening

물리적인 객체가 필요하지 않은 Layout Container를 제거한다.

### Dependency Analysis

상태 변경에 영향을 받는 UI Property 및 Layout을 분석한다.

### Common Subexpression Elimination

동일한 표현식, 스타일 및 계산 결과를 공유한다.

### Resource Deduplication

동일한 Texture, Material, Font, Sprite 등의
중복 참조 및 리소스 생성을 방지한다.

### Loop Specialization

Repeat 및 Grid의 정형적인 레이아웃을 특수화한다.

### Template Sharing

반복되는 UI 구조를 공유 Template으로 표현한다.

### Automatic Virtualization

대규모 Collection UI에서 화면에 필요한
인스턴스만 생성 및 유지한다.

### Lifetime Analysis

UI 객체의 생성 및 해제 패턴을 분석하고,
Pooling 및 재사용 전략을 적용하는 것을 고려한다.

### Data-Oriented Lowering

객체 기반 UI Tree를 연속적인 배열 또는
실행 효율이 높은 데이터 구조로 변환한다.

### Backend-specific Optimization

Backend 특성에 적합한 최적화를 적용한다.

- Unity: Layout Elimination, Canvas Partitioning
- Godot: Node Elimination, Custom Drawing
- Three.js: Mesh Instancing, Material Sharing
- Web: DOM Reduction, Batched Updates


# 10. Layout Optimization

## 10.1 Static Layout Compilation

다음 UI 정의를 가정한다.

    column {
        position 100 200
        padding 16
        spacing 8

        image "portrait" {
            size 64 64
        }

        text "name" {
            size 200 24
        }

        progressBar "hp" {
            size 200 16
            value (bind Player.HealthRatio)
        }
    }

모든 레이아웃이 정적으로 결정 가능하다면
다음과 유사한 LIR을 생성할 수 있다.

    CREATE_IMAGE portrait 116 216 64 64
    CREATE_TEXT  name     116 288 200 24
    CREATE_BAR   hp       116 320 200 16

    BIND_VALUE hp Player.HealthRatio

런타임에는 Column, Padding 등의
물리적인 Layout Object가 존재할 필요가 없다.

HP가 변경되어도 레이아웃의 크기 및 위치에
영향이 없다면 Layout Recalculation을 수행하지 않는다.

단, 해상도, 부모 Constraint, Intrinsic Size 등의
변경에 따라 결과가 달라지는 경우에는
해당 계산을 런타임 Layout Program으로 남겨야 한다.


## 10.2 Static Layout Dependency Analysis

컴파일러가 다음 사항을 분석할 수 있어야 한다.

- 어떤 Property가 어떤 State에 의존하는가?
- 어떤 Property 변경이 Measure를 유발하는가?
- 어떤 Property 변경이 Arrange를 유발하는가?
- 어떤 변경이 부모 Layout에 영향을 미치는가?
- 어떤 변경이 렌더링에만 영향을 미치는가?
- 어떤 Layout 영역이 서로 독립적인가?

Logical UI Tree와 실제 Dependency Graph는
동일한 구조일 필요가 없다.

예시:

Player.Health
  -> HealthBar.Fill

Screen.Size
  -> HUD.Layout
  -> Inventory.Layout

Inventory.Items
  -> Inventory.VisibleSlots
  -> Inventory.GridLayout

상태 변경마다 UI Tree 전체를 탐색하거나
전체 Virtual DOM Diff를 수행할 필요가 없도록 한다.


## 10.3 Layout Boundary

Layout 변경이 상위 계층으로 전파되는 범위를
컴파일러가 분석하고 제한한다.

고정 크기 Panel:

- 내부 콘텐츠 변경이 외부 크기에 영향을 주지 않는다면
  상위 Measure 및 Arrange를 생략할 수 있다.

Auto-size Panel:

- 내부 콘텐츠 변경이 부모 크기에 영향을 줄 수 있으므로
  필요한 범위까지 변경을 전파한다.

X축과 Y축의 의존성을 독립적으로 분석하는 것도 고려한다.

Layout Boundary의 유효성은 크기 외에도
Clipping, Intrinsic Size, Baseline 및 기타 Constraint에
영향받을 수 있다.


## 10.4 Dirty Flags

Dirty State를 세분화한다.

예시:

    [<System.Flags>]
    type DirtyFlags =
        | None       = 0
        | Structure  = 1
        | Measure    = 2
        | Arrange    = 4
        | Transform  = 8
        | Geometry   = 16
        | Material   = 32
        | Text       = 64
        | Visibility = 128
        | HitTest    = 256
        | Clip       = 512

상태 변경에 따라 필요한 작업만 수행한다.

예시:

- HP 변경: Geometry 또는 Material
- Button Color 변경: Material 또는 Vertex Data
- 고정 크기 Text 변경: Text, Geometry
- Auto-size Text 변경: Text, Measure, Arrange
- Item 추가: Structure, Arrange
- Panel 이동: Transform, HitTest
- 해상도 변경: 영향받는 Measure, Arrange

Dirty Flag의 정확한 의미와 갱신 비용은
Backend에 따라 달라질 수 있다.


## 10.5 Automatic Virtualization

Repeat와 Layout의 의미를 컴파일러가 이해할 경우
대규모 Collection UI를 자동으로 가상화할 수 있다.

예시:

    scrollView {
        grid {
            columns 8
            cellSize 64 64
            spacing 4

            for item in bind Inventory.Items do
                itemSlot item
        }
    }

아이템이 1,000개이더라도 화면에 5행만 표시되고,
상하 각각 1행의 Overscan을 사용한다면
8 * (5 + 2) = 56개의 슬롯 인스턴스만 유지할 수 있다.

이는 고정 크기 Grid를 가정한 구조적 예시이며,
실제 CPU 또는 FPS 개선율은 아니다.

고려할 사항:

- Stable Item Keys
- Visible Range Calculation
- Overscan
- Object Pooling
- Scroll Offset
- Selection State
- Focus Navigation
- Variable Item Size
- Item Recycling
- Dynamic Insertion / Removal

가상화된 항목의 논리적 상태와
물리적 인스턴스의 수명은 분리되어야 한다.


# 11. Runtime Architecture

## 11.1 Functional Authoring, Data-Oriented Execution

F#의 함수형 데이터 구조를
실제 런타임에서도 그대로 사용할 필요는 없다.

권장되는 방향:

Authoring / Compiler:
- F#
- Immutable Records
- Discriminated Unions
- Computation Expressions
- Functional Composition

Runtime:
- C# 또는 Target-native Language
- Flat Arrays
- Structs
- Dirty Bitsets
- Dependency Tables
- Object Pools
- Data-oriented Layout Buffers

F#은 개발 생산성과 분석 가능성을 담당하고,
런타임은 실행 효율성을 담당하도록 분리할 수 있다.

단, Data-Oriented Design의 도입 자체가
성능 향상을 보장하지는 않으므로 프로파일링으로 검증한다.


## 11.2 Runtime Data Structures

예시적인 Structure of Arrays:

    public struct LayoutBuffer
    {
        public NativeArray<float> X;
        public NativeArray<float> Y;
        public NativeArray<float> Width;
        public NativeArray<float> Height;

        public NativeArray<int> Parent;
        public NativeArray<uint> DirtyFlags;
        public NativeArray<int> DependencyOffset;
    }

이 구조는 Unity-specific Runtime 구현 후보이다.

공통 IR이 Unity의 NativeArray에 의존해서는 안 된다.

다른 Backend는 각 환경에 적합한 데이터 구조를 사용한다.

예시:

- Godot PackedArray
- JavaScript TypedArray
- ArrayBuffer
- C# Array / Span
- Native Memory Buffer

목표:

- CPU Cache Locality 개선
- GC Allocation 감소
- Component Lookup 제거
- 불필요한 Object Traversal 감소
- Dirty Node의 효율적인 탐색
- Batch Update
- Parallelizable Computation


## 11.3 Reactive Runtime

R3를 .NET 환경의 Reactive Binding 구현 후보로 고려한다.

R3의 역할:

- Game State 변경 감지
- Reactive Property
- Event Stream
- UI State Synchronization
- Subscription Lifecycle Management

R3가 전체 Layout System을 직접 제어하도록 만들지는 않는다.

권장되는 데이터 흐름:

Game State
  -> Reactive Notification
  -> Compiled Dependency Table
  -> Dirty Flags
  -> Batched Update
  -> Backend

모든 UI Node 및 Property에 개별 Observable Chain을
생성하는 방식은 신중하게 검토한다.

Reactive Programming과 Data-Oriented Runtime은
각각 다른 문제를 해결하기 위한 개념이다.


## 11.4 Async Orchestration

Unity Backend에서는 UniTask를 활용할 수 있다.

활용 후보:

- Async Asset Loading
- UI Initialization
- Scene Integration
- Compiled Artifact Loading
- Hot Reload
- Animation Orchestration
- Cancellation

UniTask는 Unity-specific Adapter의 의존성으로 취급한다.

Core Compiler 및 IR은 UniTask에 의존하지 않는다.

Godot 및 Web에서는 각 환경의 비동기 메커니즘을 사용한다.


## 11.5 Incremental Update

상태 변경에 따라 다음 작업을 구분한다.

- Property Update
- Layout Update
- Style Update
- Geometry Update
- Structural Update
- Resource Update

정적인 의존성이 알려진 경우에는
전체 UI Tree Diff 대신 직접적인 갱신 프로그램을
생성하는 것을 고려한다.

동적인 UI 구조에서는 Stable ID 기반의
Reconciliation을 수행할 수 있다.

Incremental Update는 Frame 단위로 병합할 수 있어야 한다.


# 12. Serialization and Artifact Formats

## 12.1 Logical Schema vs Physical Format

IR의 논리적인 데이터 모델과
직렬화 방식은 분리한다.

MorphUI가 특정 Serializer에 종속되지 않도록 한다.

지원 후보:

JSON:
- AI Authoring
- Debugging
- Inspection
- Interoperability
- Structured Mutation
- Cross-language Exchange

MemoryPack:
- 신뢰된 .NET 환경의 Binary Artifact
- Fast Serialization / Deserialization
- Unity 또는 Godot C# Runtime
- Runtime Loading Optimization

MessagePack / FlatBuffers:
- Cross-language Binary Format 후보
- 비.NET 환경과의 Binary Interoperability

Custom Binary Format:
- 장기적으로 필요한 경우 검토
- Layout 및 Binding Program 특화
- Compact Runtime Representation


## 12.2 MemoryPack Integration

MemoryPack은 MorphUI의 최적화된 Binary Artifact를
생성하는 수단으로 고려한다.

F#의 ADT 및 복잡한 함수형 구조를
그대로 직렬화하는 방향보다는,
명시적인 Serializable DTO 또는 Flat Buffer로
Lowering한 뒤 사용하는 방식을 우선 검토한다.

MemoryPack을 엔진 중립적인 IR의 유일한
표준 Serialization Format으로 지정하지 않는다.

외부에서 전달받은 신뢰할 수 없는 Binary Artifact를
안전한 검증 없이 역직렬화하지 않는다.

실제 적용 전 확인할 사항:

- Unity AOT / IL2CPP 호환성
- Source Generator 제약
- Schema Evolution
- Version Compatibility
- Cross-language Support
- Deserialization Safety
- Package Maintenance


## 12.3 Binary Optimization

Binary Artifact에 적용할 수 있는 최적화:

- String Interning
- String Table
- Style Deduplication
- Asset Reference Table
- Flat Node Array
- Compact Enum
- Binding Expression Bytecode
- Animation Keyframe Packing
- Shared Component Template
- Dependency Table Compression
- Resource IDs

Binary Artifact는 다음 정보를 포함하는 것을 고려한다.

- Format Version
- Schema Version
- Compiler Version
- Backend Identifier
- Feature Flags
- Target Capabilities
- Resource Dependencies
- Content Hash

직렬화 속도뿐 아니라 전체 Loading Pipeline의 비용을 측정한다.


## 12.4 Artifact Categories

Authoring Artifact:
- F# Source
- JSON HIR
- Component Library

Intermediate Artifact:
- Normalized MIR
- Semantic Metadata
- Validation Report

Runtime Artifact:
- Target-specific LIR
- Optimized Binary
- Resource References
- Runtime Program

Native Export Artifact:
- Unity Prefab
- UXML / USS
- Godot TSCN / TRES
- HTML / CSS / JS
- Three.js Module
- Phaser Module


# 13. Multi-target Backend Architecture

## 13.1 Backend Responsibilities

Backend는 공통 IR을 특정 실행 환경에 적합하게 변환한다.

Backend의 역할:

- Capability Declaration
- Target Validation
- Target-specific Lowering
- Resource Mapping
- Native Object Creation
- Layout Application
- Rendering
- Event Mapping
- State Binding
- Lifecycle Management
- Runtime Inspection
- Profiling
- Native Export

Backend API는 특정 엔진의 API를
Core Compiler에 노출하지 않도록 설계한다.


## 13.2 Deployment Modes

MorphUI는 세 가지 주요 배포 방식을 지원하는 것을 목표로 한다.

### Tool-time Import

컴파일된 UI를 엔진 에디터에서 읽고
Native UI Scene 또는 Prefab을 생성한다.

예시:

- Unity Editor Importer
- Unity Prefab Generation
- Godot Scene Generation
- Editor-time UI Preview

장점:

- 기존 엔진 워크플로와 호환
- 시각적 에디터 사용 가능
- 런타임 Loader가 필요하지 않을 수 있음

### Runtime Assembly

런타임에서 Binary 또는 JSON Artifact를 읽고
UI를 동적으로 구성한다.

예시:

- Dynamic UI Loading
- Live UI Update
- Content-driven UI
- Modular UI
- Remote UI Configuration

장점:

- 동적인 UI 구성
- Hot Reload
- 데이터 기반 배포
- 공통 런타임 최적화 적용 가능

### Native Export

MorphUI에서 대상 환경의 Native Code 또는
Native Asset을 직접 생성한다.

예시:

- HTML / CSS / JS
- Three.js
- Phaser
- Unity UXML / USS
- Godot TSCN / TRES

Native Export 결과는 가능한 경우
MorphUI 런타임 의존성을 최소화한다.

단, 동적 Binding과 Action에는
필요한 런타임 Adapter가 포함될 수 있다.


## 13.3 Backend Capabilities

각 Backend가 지원하는 기능을 명시한다.

예시:

- Absolute Layout
- Flex Layout
- Grid Layout
- World-space UI
- Texture Rendering
- Vector Drawing
- Custom Shader
- Clipping
- Masking
- Animation
- Focus Navigation
- Gamepad Input
- Text Input
- Virtualization
- Native Export
- Custom Rendering
- Hot Reload

지원하지 않는 기능을 조용히 무시하지 않는다.

Fallback, Approximation 또는 Compilation Error를
명시적으로 선택할 수 있어야 한다.


## 13.4 Rendering Consistency

모든 Backend에서 Pixel-perfect 결과를
보장하는 것은 초기 목표로 설정하지 않는다.

우선적으로 다음 일관성을 목표로 한다.

- Semantic Consistency
- Layout Intent Consistency
- Interaction Consistency
- State Binding Consistency

Pixel-perfect Rendering은 다음 요소가 필요할 수 있다.

- Shared Layout Engine
- Font Shaping
- Text Measurement
- Coordinate Conventions
- DPI Handling
- Shared Rendering Backend

필요에 따라 별도의 Rendering Profile을 도입한다.


# 14. Unity Backend

Unity는 MorphUI가 해결하려는 기존 게임 UI 성능 문제를
직접 검증하기에 중요한 Backend이다.


## 14.1 Level 1 — Native uGUI Backend

기존 uGUI 객체 및 컴포넌트를 생성한다.

- GameObject
- RectTransform
- Image
- TextMeshPro
- Button
- LayoutGroup
- Canvas
- EventSystem

장점:

- 기존 에셋 및 워크플로 호환성
- 익숙한 엔진 에디터 구조
- Native Interaction 사용

단점:

- 계층 및 Layout 비용이 남을 수 있음


## 14.2 Level 2 — Optimized uGUI Backend

MorphUI 자체 Layout System을 사용하고,
uGUI는 렌더링 및 상호작용에 활용한다.

- Static Layout Compilation
- Tree Flattening
- LayoutGroup Elimination
- Incremental Layout
- Dirty Flags
- Canvas Partitioning
- Automatic Virtualization
- Object Pooling

논리적인 Layout Container를
물리적인 GameObject로 생성하지 않을 수 있다.

이 Backend는 기존 생태계 호환성과
성능 최적화 사이의 균형을 위한 핵심 후보이다.


## 14.3 Level 3 — Custom Rendering Backend

GameObject 기반 UI 실행 구조에서
상당 부분 독립적인 Backend를 구현한다.

- Custom Layout
- Flat Runtime Buffers
- Custom Hit Testing
- Mesh Generation
- Mesh Batching
- Text Rendering Integration
- Material Management
- Custom Rendering

최적화 잠재력이 높지만 구현 및 유지보수 비용도 높다.

초기부터 완전한 자체 Renderer를 구축하는 것은
필수 요구사항이 아니다.


## 14.4 Canvas Partitioning

UI의 변경 빈도와 렌더링 특성을 분석하여
Canvas 분할 전략을 생성할 수 있다.

예시:

Static Canvas:
- 고정 배경
- 변경 빈도가 낮은 정보

State-driven Canvas:
- HP
- MP
- Character Status

High-frequency Canvas:
- Minimap
- Cooldown
- Timer

Transient Canvas:
- Damage Text
- Temporary Notification
- Combat Effects

고려할 요소:

- Update Frequency
- Material Sharing
- Texture Sharing
- Rendering Order
- Masking
- Clipping
- Canvas Rebuild Cost
- Draw Call Cost

Canvas를 무조건 많이 분할하는 것이
성능상 유리하다고 가정하지 않는다.

실측 데이터를 활용한 분할 전략 개선을
장기적인 최적화 후보로 고려한다.


## 14.5 Unity UI Toolkit Backend

UI Toolkit의 Native Asset을 생성하거나
Runtime VisualElement를 구성할 수 있어야 한다.

지원 후보:

- UXML Export
- USS Export
- VisualElement Generation
- Style Mapping
- Binding Adapter
- Event Adapter

uGUI와 UI Toolkit은 서로 다른 Backend로 취급한다.


# 15. Godot Backend

Godot은 Native UI와 Custom Drawing을 모두 지원하는
Backend 후보이다.


## 15.1 Native Backend

Godot의 기존 Control 및 Container를 사용한다.

- Control
- PanelContainer
- MarginContainer
- VBoxContainer
- HBoxContainer
- GridContainer
- TextureRect
- Label
- Button
- ScrollContainer

Tool-time 및 Runtime Assembly를 지원할 수 있다.


## 15.2 Optimized Native Backend

컴파일된 Layout Bounds를 이용하여
Container 의존성을 줄인 구조를 생성한다.

- Flat Control Hierarchy
- Precomputed Bounds
- Incremental Updates
- Reduced Container Usage


## 15.3 Custom Drawing Backend

CanvasItem 또는 Control의 Custom Drawing을 활용한다.

- Flat Layout Buffer
- Cached Draw Commands
- Draw Rectangle
- Draw Texture
- Draw Text
- Custom Hit Testing

논리적 UI Node 전체를 Godot Node로 생성하지 않고
필요한 요소를 직접 그리는 방식을 지원할 수 있다.

단, Custom Drawing은 다음 기능을
별도로 구현하거나 통합해야 할 수 있다.

- Focus Navigation
- Input Handling
- Hit Testing
- Accessibility
- Clipping
- Text Input


## 15.4 Language Integration

두 가지 구현 방향을 고려한다.

GDScript:
- 경량 Backend
- JSON IR 소비
- 엔진 중립성 검증
- Native Workflow

C#:
- .NET Runtime 공유
- R3 활용
- MemoryPack 활용
- C# Runtime Library 활용

Core Architecture는 어느 쪽에도 종속되지 않는다.


# 16. Three.js Backend

Three.js는 실제 3D Scene에 UI를 배치할 수 있는
WebGL 기반 Backend 후보이다.

단순한 HTML Overlay 생성에만 제한하지 않는다.

지원 후보:

- Screen-space UI
- World-space UI
- PlaneGeometry
- Mesh
- Material
- Texture
- CanvasTexture
- Text Renderer Integration
- Raycasting
- InstancedMesh

반복되는 UI는 Geometry 및 Material 호환성에 따라
InstancedMesh로 변환하는 것을 고려한다.

텍스처 또는 Material이 서로 다른 경우에는
Atlas 및 Batching 전략이 추가로 필요할 수 있다.

다음 요소의 의미를 명확하게 변환해야 한다.

- UI Coordinates
- World Coordinates
- Scale
- Depth
- Rendering Order
- Transparency
- Hit Testing
- Clipping


# 17. HTML and Phaser Backends

## 17.1 HTML Backend

HTML Backend는 다음 용도로 중요하다.

- Fast Preview
- Debugging
- Browser-based Authoring Tools
- Cross-platform Export
- Visual Regression Testing
- AI Rendering Feedback

지원 후보:

- HTML DOM Generation
- CSS Generation
- JavaScript Binding
- Native HTML Export
- Responsive Layout
- DOM Inspection

초기에는 Browser의 기존 Layout Engine을 활용할 수 있다.

자체 Layout Engine을 사용하는 방식과
Native CSS Layout을 사용하는 방식을
필요에 따라 분리할 수 있다.


## 17.2 Phaser Backend

Phaser의 Display List 및 GameObject를 활용한다.

- Sprite
- Text
- Image
- Container
- Graphics
- Input Event

HTML DOM Overlay와 Scene-native UI는
서로 다른 Backend Mode로 취급할 수 있다.

MorphUI의 모든 UI 기능이 Phaser에서
동일하게 지원된다고 가정하지 않는다.


# 18. AI Integration

## 18.1 AI as an Authoring Frontend

AI는 다음 방식으로 UI를 작성할 수 있다.

- F# DSL Generation
- Semantic HIR Generation
- Structured Patch Generation
- Component Composition
- Design Token Selection

AI가 반드시 F# 문법만 사용해야 하는 것은 아니다.

JSON IR 또는 구조화된 Operation을 통해서도
동일한 UI를 생성 및 수정할 수 있어야 한다.


## 18.2 Structured Mutation

AI가 UI 전체를 매번 재생성할 필요가 없도록 한다.

Stable Node ID 기반의 Mutation Operation을 제공한다.

예시:

    {
      "op": "setProperty",
      "target": "inventory.grid",
      "property": "columns",
      "value": 8
    }

    {
      "op": "moveNode",
      "target": "hud.minimap",
      "parent": "hud.topRight"
    }

지원 후보:

- AddNode
- RemoveNode
- MoveNode
- ReplaceNode
- SetProperty
- SetStyle
- SetBinding
- SetAction
- SetComponent
- SetVisibility
- SetConstraint
- SetAnimation
- SetDesignToken

Patch Operation은 다음 기능과 연동한다.

- Schema Validation
- Type Validation
- Transaction
- Undo / Redo
- Version Check
- Conflict Detection
- Incremental Compilation

Mutation이 DSL Source에 반영되어야 하는 경우
Source Mapping 또는 명시적인 Source Rewrite 정책이 필요하다.

F# 코드와 IR을 항상 손실 없이 양방향 변환할 수 있다고
가정하지 않는다.


## 18.3 Agent Tool API

AI Agent가 UI를 조회하고 조작할 수 있는
구조화된 API를 제공한다.

MCP Server는 가능한 인터페이스 중 하나이다.

Core API는 특정 Agent Protocol에 종속되지 않는다.

Tool 후보:

get_ui_tree
- 전체 UI 구조 조회

query_nodes
- Semantic Role 및 Property 기반 Node 검색

get_node
- 특정 Node 상세 조회

get_component_schema
- Component 명세 조회

get_design_tokens
- 프로젝트 디자인 시스템 조회

get_game_bindings
- 사용 가능한 게임 데이터 조회

get_backend_capabilities
- 대상 Backend의 기능 조회

apply_patch
- 구조화된 UI 변경

validate_ui
- 타입 및 Semantic Validation

compile_ui
- 대상 Backend로 컴파일

render_preview
- 특정 상태 및 Viewport로 렌더링

inspect_layout
- 실제 Bounds 및 Layout 정보 조회

simulate_input
- 입력 및 상호작용 테스트

get_diagnostics
- Compiler 및 Runtime 진단 조회

get_performance_report
- 성능 측정 결과 조회

rollback
- 변경 사항 복구


## 18.4 AI Feedback Loop

AI 기반 UI 개발이 다음과 같은 반복 구조를
가질 수 있도록 한다.

Generate
  -> Validate
  -> Compile
  -> Render
  -> Inspect
  -> Evaluate
  -> Refine

AI에게 Screenshot만 제공하는 것이 아니라
구조화된 정보도 함께 제공한다.

- Logical UI Tree
- Actual Layout Bounds
- Clipping Information
- Visible Elements
- Semantic Roles
- Input Regions
- Focus Graph
- Binding Errors
- Overflow Diagnostics
- Performance Metrics

예시 Diagnostic:

    {
      "severity": "warning",
      "code": "UI_LAYOUT_OVERFLOW",
      "node": "inventory.grid",
      "viewport": [1280, 720],
      "overflow": {
        "horizontal": 42,
        "vertical": 0
      },
      "relatedNodes": [
        "inventory.panel",
        "inventory.grid"
      ]
    }

AI는 해당 정보를 기반으로 전체 UI를 다시 생성하는 대신
문제가 있는 Node를 수정할 수 있다.


## 18.5 Semantic Query

AI가 다음과 같은 요청을 이해하고 실행할 수 있도록 한다.

- 체력이 30% 이하일 때 체력바를 점멸시킨다.
- 전투 중 핵심 정보 이외의 UI를 숨긴다.
- 모바일 환경에서 Skill Button을 하단에 배치한다.
- 인벤토리를 6열에서 8열로 변경한다.
- Legendary Item의 테두리를 금색으로 변경한다.
- 게임패드로 모든 Inventory Slot을 탐색할 수 있게 한다.
- 16:9, 21:9 및 세로 화면에 대응하도록 수정한다.
- 특정 Layout의 성능 문제를 분석하고 개선한다.

AI는 엔진의 저수준 구현보다
UI의 의미와 사용자 의도에 집중해야 한다.


## 18.6 AI Context Efficiency

모든 세부 Node와 Backend 구현을
AI의 Context Window에 전달하지 않는다.

필요한 정보만 점진적으로 조회할 수 있어야 한다.

- Semantic Component Summary
- Node Subtree Query
- Property Query
- Dependency Query
- Component Schema
- Diagnostic Query
- Source Location

목표:

- Context Token Reduction
- Generation Token Reduction
- Lower API Cost
- Fewer Invalid Operations
- Better Localized Edits
- Reduced Regression Risk


## 18.7 AI Training and Evaluation Data

공통 IR은 장기적으로 엔진 중립적인
UI 학습 및 평가 데이터 구축에 활용할 수 있다.

데이터셋 후보:

- Natural Language -> UI IR
- Screenshot -> UI IR
- UI IR + Requirement -> UI Patch
- UI IR + Diagnostic -> Corrective Patch
- UI IR + Style Reference -> Style Patch
- UI IR + Platform -> Responsive UI IR
- UI IR + Game State -> Rendered Screenshot
- UI IR + Profiling Data -> Optimization Patch

AI 모델 자체를 학습시키는 것은
Core Product의 필수 요구사항이 아니다.

기존 LLM과 Agent를 대상으로도
충분히 활용할 수 있어야 한다.


# 19. Inspection, Debugging and Tooling

## 19.1 UI Inspector

논리적 구조와 물리적 실행 구조를
동시에 확인할 수 있어야 한다.

지원 후보:

- Logical Tree View
- Physical Tree View
- Node Mapping
- Layout Bounds Overlay
- Semantic Role Inspection
- Computed Style
- Dependency Graph
- Binding Inspection
- Event Inspection
- Focus Navigation Graph
- Runtime State Snapshot


## 19.2 Optimization Report

컴파일러가 어떤 최적화를 수행했는지
개발자와 AI에게 설명할 수 있어야 한다.

예시:

    [MorphUI Optimization Report]

    Logical nodes:           1284
    Physical nodes:           416
    Eliminated containers:    868

    Layout boundaries:         24
    Virtualized collections:    3
    Canvas partitions:          4

    Warnings:
      UI-PERF-004
      inventory.tooltip.description

      Text size affects ancestor layout.

    Suggestion:
      Constrain width or introduce layout boundary.

위 숫자는 가상의 리포트 예시이며,
실제 MorphUI 성능 측정 결과가 아니다.


## 19.3 Source Mapping

HIR, MIR, LIR 및 실제 Runtime Object의
연결 관계를 추적할 수 있어야 한다.

예시:

F# Source Location
  -> HIR Component ID
  -> MIR Node IDs
  -> LIR Instruction Range
  -> Backend Runtime Objects

Flattening으로 물리적 Node가 제거되더라도
논리적 Source를 추적할 수 있어야 한다.

Source Mapping은 Debugging, AI Mutation,
Optimization Report에 활용할 수 있다.


## 19.4 Hot Reload

Authoring Source 또는 IR이 변경되면
필요한 부분만 다시 컴파일하고 반영한다.

가능한 경우 다음 상태를 유지한다.

- Selected Item
- Focused Element
- Scroll Offset
- Text Input
- Animation State
- UI Local State

Stable ID 및 Component Compatibility를 기반으로
State Preservation을 수행하는 것을 고려한다.

Hot Reload를 위해 게임 전체를 재시작할 필요가 없도록 한다.


## 19.5 CLI

CLI 명령어 예시:

    morph compile inventory.fsx --target godot
    morph compile inventory.fsx --target unity-ugui
    morph compile inventory.fsx --target three
    morph export inventory.fsx --target html
    morph validate inventory.fsx
    morph inspect inventory.json
    morph optimize inventory.json
    morph watch inventory.fsx
    morph diff before.json after.json
    morph patch inventory.json patch.json
    morph benchmark
    morph doctor

명령어 및 인터페이스는 제안 사항이며
실제 구현에 따라 변경할 수 있다.


# 20. Performance and Benchmarking

## 20.1 Performance Objectives

MorphUI의 성능 목표:

- Unnecessary Layout Recalculation Reduction
- Reduced Physical Node Count
- Reduced GC Allocation
- Reduced Component Lookup
- Improved CPU Cache Locality
- Reduced Main Thread Work
- Efficient Incremental Updates
- Efficient Resource Sharing
- Efficient Runtime Loading

모든 UI에서 기존 Native Backend보다
빠르다고 주장하지 않는다.

실제 성능은 UI 구조, 변경 패턴, 렌더링 전략,
Backend 및 하드웨어에 따라 달라진다.


## 20.2 Benchmark Baselines

다음 구현을 구분하여 비교한다.

A. Conventional Native UI
- 기존 엔진의 일반적인 계층형 UI

B. Manually Optimized Native UI
- 수동 Layout 최적화
- 수동 Virtualization
- 수동 Object Pooling
- 수동 Batching

C. MorphUI Compiled UI
- 자동 Compiler Optimization

D. MorphUI Custom Renderer
- 자체 렌더링 및 Data-Oriented Execution

B를 대조군에 포함하는 것이 중요하다.

MorphUI의 핵심 가치는 수동으로 최적화 가능한 UI를
자동으로 효율적인 형태로 생성할 수 있다는 점이다.


## 20.3 Benchmark Workloads

- Initial UI Creation
- Large Inventory Grid
- Large Scrollable List
- Deeply Nested Layout
- Frequent State Changes
- Text Changes
- Dynamic Resolution
- Item Insertion / Removal
- Scrolling
- Layout Animation
- Visibility Changes
- UI Tree Mutation
- Binary Artifact Loading

대표적인 UI 시나리오:

- RPG Inventory
- Character Equipment
- Combat HUD
- Skill Tree
- Quest Journal
- Shop
- Large Leaderboard


## 20.4 Metrics

Runtime Metrics:
- Layout CPU Time
- Main Thread CPU Time
- Total CPU Frame Time
- GPU Frame Time
- GC Allocation
- Memory Usage
- Physical Node Count
- Draw Calls
- Batch Count
- Canvas Rebuild Time
- P50 Frame Time
- P95 Frame Time
- P99 Frame Time

Compiler Metrics:
- Compilation Time
- Incremental Compilation Time
- Artifact Size
- Serialization Time
- Deserialization Time
- Optimization Ratio
- Eliminated Node Count
- Precomputed Layout Ratio

Developer / AI Metrics:
- Authoring Code Size
- Generation Token Count
- Modification Token Count
- Compilation Success Rate
- UI Modification Success Rate
- Task Completion Time
- Regression Rate
- Cross-backend Portability
- Visual Accuracy


## 20.5 Benchmark Methodology

- 동일한 시각적 결과 및 동작을 목표로 비교한다.
- 동일한 에셋과 데이터셋을 사용한다.
- 동일한 상태 변경 패턴을 사용한다.
- 하드웨어와 엔진 버전을 기록한다.
- Warm-up 이후 측정한다.
- 여러 번 반복 측정한다.
- Editor 및 Standalone Runtime을 구분한다.
- VSync 및 Frame Limit의 영향을 기록한다.
- 평균뿐 아니라 분포와 Percentile을 기록한다.
- 최적화 기법의 효과를 개별적으로 측정한다.

다음 효과를 혼동하지 않는다.

- Layout Elimination
- Tree Flattening
- Virtualization
- Custom Rendering
- Batching
- Serialization Optimization

서로 다른 렌더링 방식을 비교할 때에는
성능 향상의 원인을 명확하게 구분한다.


## 20.6 Profile-Guided Optimization

장기적으로 실제 Profiling Data를 기반으로
Compiler Optimization Strategy를 개선하는 것을 고려한다.

활용 후보:

- Canvas Partitioning
- Pool Size
- Overscan
- Update Frequency Classification
- Batch Strategy
- Layout Boundary Placement
- Resource Grouping

이는 일반적인 컴파일러의
Profile-Guided Optimization 개념과 유사하다.

단, 초기부터 PGO 구현을 필수화하지 않는다.


# 21. Validation and Correctness

## 21.1 Validation Layers

Schema Validation:
- IR 데이터 구조 검사

Type Validation:
- Property 및 Binding Type 검사

Semantic Validation:
- UI 구조 및 의미 검사

Layout Validation:
- Constraint 및 Layout Cycle 검사

Capability Validation:
- Backend 지원 여부 검사

Resource Validation:
- Asset Reference 및 Dependency 검사

Runtime Validation:
- Binding, State, Event 및 Layout 검사


## 21.2 Correctness Constraints

최적화는 의미를 보존해야 한다.

다음 동작이 달라지지 않도록 검증한다.

- Visual Appearance
- Relative Layout
- Input Region
- Event Ordering
- Focus Navigation
- Accessibility
- State Binding
- Visibility
- Clipping
- Transform
- Animation
- Z-order

정확한 의미 보존이 불가능한 최적화는
자동으로 적용하지 않거나 명시적인 허용을 요구한다.


## 21.3 Test Strategy

- Unit Tests
- Compiler Pass Tests
- IR Serialization Round-trip Tests
- Golden Artifact Tests
- Property-based Tests
- Backend Conformance Tests
- Layout Constraint Tests
- Visual Regression Tests
- Input Simulation Tests
- State Preservation Tests
- Performance Regression Tests

F# 기반 Compiler에는 FsCheck와 같은
Property-based Testing 도구를 활용할 수 있다.

동일한 입력 및 설정으로 컴파일했을 때
가능한 한 결정적인 결과가 생성되도록 한다.


## 21.4 Security

AI가 생성한 IR 및 외부 Artifact는
검증되지 않은 입력으로 취급한다.

고려할 사항:

- Schema Validation
- Maximum Node Count
- Maximum Recursion Depth
- Resource Limits
- Expression Evaluation Limits
- Asset Reference Validation
- Action Allowlist
- Patch Authorization
- Safe Deserialization

UI IR이 임의의 Host Code 실행 통로가
되지 않도록 설계한다.

등록된 Action 및 Expression Extension은
Host Application의 명시적인 권한 범위 안에서 실행한다.


# 22. Suggested Technology Stack

Core Compiler:
- F#
- .NET
- Functional Data Structures
- Computation Expressions
- Pattern Matching

Schema and Runtime DTO:
- F# Records / C# Records
- Explicit Serialization Schema

Serialization:
- System.Text.Json
- MemoryPack
- MessagePack / FlatBuffers as alternatives

Reactive Runtime:
- R3 where appropriate

Unity Async:
- UniTask

Unity Runtime Optimization:
- C#
- NativeArray
- Burst
- Job System

Godot:
- GDScript
- Godot C#
- Control
- CanvasItem

Web:
- TypeScript
- Three.js
- Phaser
- HTML / CSS
- TypedArray
- Vite

Testing:
- xUnit or equivalent
- FsCheck
- BenchmarkDotNet
- Playwright
- Engine-specific Profilers

AI Integration:
- JSON Schema
- Structured Tool API
- MCP Adapter
- CLI
- AGENTS.md

각 기술은 목적에 적합할 경우 활용한다.

특정 라이브러리를 사용하기 위해
Core Architecture를 왜곡하지 않는다.


# 23. Suggested Repository Structure

MorphUI/
  src/
    MorphUI.Core/
      Ast/
      Components/
      Layout/
      Styles/
      Bindings/
      Semantics/

    MorphUI.Dsl/
      Builders/
      ComputationExpressions/
      Combinators/

    MorphUI.IR/
      HIR/
      MIR/
      LIR/
      Schema/

    MorphUI.Compiler/
      Pipeline/
      Validation/
      Analysis/
      Optimization/
      Lowering/

    MorphUI.Serialization/
      Json/
      Binary/

    MorphUI.Runtime/
      State/
      Binding/
      Layout/
      Dependency/
      Reconciliation/

    MorphUI.Backends.Abstractions/

    MorphUI.Cli/

    MorphUI.Agent/

  backends/
    unity/
      Editor/
      Runtime/
      UGUI/
      UIToolkit/

    godot/
      Native/
      Optimized/
      CustomDrawing/

    web/
      core/
      html/
      three/
      phaser/

  tools/
    inspector/
    playground/
    profiler/

  schemas/
    hir.schema.json
    mir.schema.json
    patch.schema.json

  examples/
    inventory/
    combat-hud/
    equipment/
    skill-tree/
    shop/
    quest-journal/

  tests/
    compiler/
    serialization/
    layout/
    conformance/
    visual/

  benchmarks/
    compiler/
    runtime/
    ai/

  docs/
    architecture/
    specification/
    design-decisions/
    backend-guide/
    agent-guide/

  PROJECT_CONTEXT.md
  AGENTS.md
  README.md

위 구조는 장기적인 모듈 분리 방향을 나타낸다.

초기부터 모든 Project 및 Directory를
독립적인 패키지로 분리할 필요는 없다.

실제 책임 경계가 확인된 후 모듈을 분리한다.


# 24. Product Positioning

MorphUI는 기존 제품의 여러 개념을 참고하지만
동일한 목적을 가진다고 가정하지 않는다.

Flutter:
- Declarative UI
- Widget Composition
- Cross-platform Rendering

React:
- Declarative Component Model
- Reconciliation
- Reactive State

Fabulous:
- F# Functional UI
- Declarative Composition
- MVU

Elmish:
- Model-View-Update
- Functional State Management

LLVM:
- Intermediate Representation
- Compiler Pass
- Target-specific Lowering

Unity UI Toolkit:
- Retained Mode UI
- Native Engine Integration

MorphUI:
- Engine-agnostic Semantic UI IR
- Functional Authoring
- Automatic UI Optimization
- Multi-target Compilation
- Native Asset Export
- AI-oriented UI Mutation
- Runtime Inspection and Validation

핵심 차별점은 특정 기술 하나가 아니라
이러한 요소들을 게임 UI 도메인에서
일관된 컴파일러 인프라로 결합하는 것이다.

다른 프로젝트가 유사한 기능을 이미 제공할 수 있으므로,
독창성 및 경쟁 우위는 별도의 시장 및 기술 조사로 검증한다.


# 25. Product Roadmap

## Phase 1 — Core Foundation

목표:
- Canonical UI Model 확립
- F# Declarative Authoring
- Compiler의 최소 기능 검증

구현 후보:
- Basic UI Primitives
- Typed AST
- Computation Expressions
- JSON IR
- Schema Validation
- Stable IDs
- Static Layout
- Component Composition
- HTML Preview Backend

Exit Criteria:
- F# DSL에서 유효한 UI IR 생성
- 결정적인 Compilation
- Browser Preview
- 기본 Layout Test 통과


## Phase 2 — Multi-target Compilation

목표:
- 엔진 독립성 검증

구현 후보:
- Backend Abstraction
- Capability System
- Godot Backend
- Three.js Backend
- Unity Backend
- Native Asset Export 기초

Exit Criteria:
- 동일한 UI 정의를 복수 Backend에서 실행
- Semantic 및 Layout 일관성 검증
- Backend-specific Diagnostic


## Phase 3 — Optimizing Compiler

목표:
- Compiler 기반 UI 성능 개선 검증

구현 후보:
- Tree Flattening
- Static Layout Compilation
- Constant Folding
- Style Deduplication
- Dependency Analysis
- Layout Boundaries
- Optimization Report

Exit Criteria:
- 물리적 계층 축소
- 의미 보존 테스트
- Native 및 수동 최적화 UI와 Benchmark 비교


## Phase 4 — Reactive Runtime

목표:
- 실제 게임 상태와 연동되는 UI 구현

구현 후보:
- Binding Expression AST
- State Graph
- Event and Action Model
- Dirty Flags
- Incremental Update
- Dynamic UI Structure
- State Preservation
- Hot Reload

Exit Criteria:
- Combat HUD 구현
- Dynamic Inventory 구현
- 불필요한 전체 Tree Rebuild 없이 갱신


## Phase 5 — AI-native Tooling

목표:
- AI Agent가 UI를 구조적으로 조작

구현 후보:
- Semantic Query API
- Patch Protocol
- Component Schema Discovery
- Validation API
- Render Preview
- Layout Inspection
- MCP Adapter
- AI Evaluation Benchmark

Exit Criteria:
- 자연어 UI 생성 및 부분 수정
- 복수 Backend에 동일한 변경 반영
- 기존 기능 회귀 여부 검증
- Native API 기반 AI 개발과 비교


## Phase 6 — Runtime Optimization

목표:
- 대규모 및 고빈도 UI에서 성능 개선

구현 후보:
- Automatic Virtualization
- Pooling
- Data-oriented Runtime
- Binary Compilation
- MemoryPack Integration
- Canvas Partitioning
- Mesh Instancing
- Parallel Layout
- Backend-specific Optimization

Exit Criteria:
- 대규모 Collection UI Benchmark
- Layout 및 Runtime 비용 분석
- Serialization 및 Loading Benchmark


## Phase 7 — Ecosystem

목표:
- 독립적인 UI 개발 생태계로 확장

구현 후보:
- Visual Editor
- Component Library
- Design System
- Additional DSL Frontends
- Figma / Design Tool Integration
- Additional Engine Backends
- Custom Renderer
- Profile-guided Optimization
- AI Dataset 및 Evaluation Infrastructure

로드맵의 Phase는 반드시 순차적인 개발 일정은 아니다.

위험도가 높은 기술적 가설을 검증하기 위해
작은 Vertical Slice를 먼저 구현할 수 있다.


# 26. Development Priorities

장기적인 기술 자산의 중요도를 고려한 우선순위:

1. Semantic UI IR and Specification
2. Compiler Architecture
3. Backend Contract
4. Validation and Semantic Correctness
5. Layout Optimization
6. AI Query and Mutation Protocol
7. Reactive Runtime
8. Functional Authoring DSL
9. Inspection and Profiling Tools
10. Serialization Optimization

F#과 MemoryPack은 중요한 구현 수단이지만,
제품의 핵심 자산은 IR Specification,
Compiler Optimization 및 Backend Ecosystem이다.


# 27. Initial Reference Applications

MorphUI의 기술을 검증할 대표적인 게임 UI:

## RPG Inventory

검증할 기능:
- Grid Layout
- Repeated Components
- Data Binding
- Virtualization
- Selection
- Tooltip
- Dynamic Insertion / Removal
- Gamepad Navigation

## Combat HUD

검증할 기능:
- Frequent State Changes
- ProgressBar
- Dirty Flag Optimization
- Animation
- Responsive Anchoring
- Rendering Partition

## Skill Tree

검증할 기능:
- Graph-like Layout
- Custom Drawing
- Interaction
- Pan and Zoom
- Conditional Styles

## Character Equipment

검증할 기능:
- Semantic Component
- Drag and Drop
- Tooltip
- Binding
- Conditional Rendering

## Quest Journal

검증할 기능:
- Dynamic List
- Text Measurement
- Localization
- Nested Layout
- Scroll

Reference Application은 단순한 예제가 아니라
Compiler 및 Backend의 Conformance Test 역할도 수행한다.


# 28. Non-goals and Constraints

다음은 초기 필수 목표가 아니다.

- 모든 게임 엔진 즉시 지원
- 모든 Native UI 기능 추상화
- 완전한 Flutter 호환성
- 완전한 CSS 호환성
- 모든 Backend에서 Pixel-perfect Rendering
- 범용 프로그래밍 언어 컴파일러 구현
- 자체 Font Shaping Engine 구현
- 모든 UI의 완전 자동 최적화
- 임의의 Host Function 직렬화
- 임의의 F# Source와 IR의 완전한 양방향 변환
- AI 모델 자체의 학습
- 특정 LLM Provider에 대한 종속
- 게임 도메인 로직 전체의 대체
- 기존 게임 엔진 전체의 대체
- 모든 UI에서 Native 구현보다 빠른 성능 보장

이러한 제약은 향후 제품 확장 가능성을
부정하는 것이 아니라 초기 아키텍처의 범위를 명확히 한다.


# 29. Open Architectural Questions

다음 사항은 아직 확정되지 않았으며
기술 검토 및 프로토타이핑을 통해 결정한다.

1. HIR / MIR / LIR의 정확한 경계
2. F# DSL의 Computation Expression 문법
3. AST와 Serializable DTO의 분리 수준
4. Canonical IR의 Schema Evolution 전략
5. Static Layout과 Dynamic Layout의 경계
6. 공통 Layout Engine 구현 범위
7. Text Measurement 추상화
8. Binding Expression Type System
9. Action 및 Effect System의 표현 방식
10. MVU와 FRP의 통합 여부
11. Runtime State Ownership
12. Incremental Compilation 전략
13. Stable ID 생성 및 충돌 관리
14. Component Instancing 및 Template Sharing
15. Backend Capability Negotiation
16. Native Export 결과의 Runtime Dependency
17. MemoryPack과 Cross-language Binary Format의 관계
18. Source Mapping 및 Source Rewrite 전략
19. Tool-time Import 결과의 수동 수정 처리
20. Hot Reload State Preservation 정책
21. Coordinate System 및 DPI Convention
22. Accessibility의 Cross-backend 표현
23. Animation 및 Timeline의 공통 모델
24. Focus Navigation 및 Event Propagation
25. Optimization Pass의 Correctness Guarantee
26. Backend-specific Extension의 표현 방식
27. Profiling Data의 표준화
28. AI Agent의 권한 및 Mutation Safety
29. Package Distribution 및 Versioning
30. 제품 라이선스 및 오픈소스 정책

AI는 이러한 사항이 이미 확정되었다고 가정하지 않는다.

의사결정 시 Trade-off, 구현 비용, 성능,
유지보수성 및 확장성을 함께 고려한다.


# 30. Guidance for AI Agents

MorphUI를 개발하거나 설계하는 AI Agent는
다음 원칙을 따른다.

- UI의 논리적 의미와 실행 구조를 분리한다.
- Core IR을 특정 엔진에 종속시키지 않는다.
- DSL과 Serialization Format을 동일시하지 않는다.
- 가능한 경우 분석 가능한 표현을 사용한다.
- 임의의 Closure를 직렬화할 수 있다고 가정하지 않는다.
- 모든 추상화를 Monad로 구현하지 않는다.
- 적절한 함수형 추상화를 선택한다.
- 최적화는 UI의 의미를 보존해야 한다.
- 필요하지 않은 전체 Tree Traversal을 지양한다.
- Runtime에서의 Allocation과 Object Count를 고려한다.
- 모든 Property에 개별 Observable을 생성하지 않는다.
- 성능 최적화는 실측을 통해 검증한다.
- 기존 Native UI 구현의 성능을 과소평가하지 않는다.
- 수동 최적화 구현을 Benchmark 대조군에 포함한다.
- 엔진별 Capability 차이를 명시한다.
- 지원되지 않는 기능을 조용히 무시하지 않는다.
- 외부 입력 및 AI Mutation을 검증한다.
- 테스트 가능하고 결정적인 Compiler Pass를 작성한다.
- 변경 시 Source Mapping 및 Stable ID를 고려한다.
- 실제 구현되지 않은 기능을 구현 완료로 표현하지 않는다.
- 검증되지 않은 성능 향상 수치를 사용하지 않는다.
- 라이브러리 선택 및 API 사용 시 현재 공식 문서를 확인한다.
- 아키텍처의 복잡도를 필요 이상으로 높이지 않는다.
- 변경 사항은 작은 Vertical Slice로 검증한다.
- 중요한 기술적 의사결정은 ADR로 기록한다.

프로젝트의 핵심 가치는 라이브러리의 수나
아키텍처 계층의 수가 아니다.

실제로 다음을 달성할 수 있는지가 중요하다.

- 인간이 쉽게 UI를 작성할 수 있는가?
- AI가 UI를 정확하게 이해하고 조작할 수 있는가?
- 동일한 UI 정의를 여러 엔진에서 사용할 수 있는가?
- Compiler가 불필요한 실행 비용을 제거할 수 있는가?
- 결과의 정확성과 성능을 검증할 수 있는가?


# 31. Final Product Statement

MorphUI is an AI-native, engine-agnostic,
optimizing UI compiler for games.

It separates semantic UI intent from physical execution,
allowing humans and AI agents to author, inspect,
modify, validate, optimize, and deploy user interfaces
across multiple game engines and rendering environments.

Its core value is not merely cross-platform UI rendering,
but a shared semantic representation that enables
automatic optimization and reliable AI-driven development.

Humans and AI declare intent.
The compiler optimizes execution.
Backends render the result.

One intent. Many engines.
